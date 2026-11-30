import ExpoModulesCore
import Foundation
import UIKit
import UniformTypeIdentifiers

@MainActor
final class TransferDocumentPicker: NSObject, UIDocumentPickerDelegate {
  // Picker presentation and selection handles belong to the main queue.
  private var pickerPromise: Promise?
  private var selections: [String: URL] = [:]
  private var existingIds: [String] = []

  func present(from controller: UIViewController?, retaining ids: [String], promise: Promise) {
    guard pickerPromise == nil, let controller, !controller.isBeingDismissed, controller.viewIfLoaded?.window != nil else {
      promise.reject("DOCUMENT_PICKER_UNAVAILABLE", "Files could not be opened.")
      return
    }
    existingIds = ids
    let picker = UIDocumentPickerViewController(forOpeningContentTypes: [.item], asCopy: false)
    picker.allowsMultipleSelection = true
    picker.isModalInPresentation = true
    picker.delegate = self
    pickerPromise = promise
    controller.present(picker, animated: true)
  }

  func documentPickerWasCancelled(_ controller: UIDocumentPickerViewController) {
    finish(status: "cancelled")
  }

  func documentPicker(_ controller: UIDocumentPickerViewController, didPickDocumentsAt urls: [URL]) {
    var seen = Set(existingIds.compactMap { selections[$0]?.standardizedFileURL })
    let unique = urls.filter { seen.insert($0.standardizedFileURL).inserted }
    guard unique.count <= TransferLimits.MaxQueuedFiles - existingIds.count else {
      finish(status: "too-many")
      return
    }
    guard !unique.isEmpty else {
      finish(status: "cancelled")
      return
    }
    let items: [[String: Any]] = unique.map { url in
      let id = UUID().uuidString
      selections[id] = url
      // Avoid provider I/O on the main thread. Size is validated when the file opens.
      return ["id": id, "filename": url.lastPathComponent.isEmpty ? "File" : url.lastPathComponent]
    }
    finish(status: "selected", items: items)
  }

  private func finish(status: String, items: [[String: Any]] = []) {
    let promise = pickerPromise
    pickerPromise = nil
    existingIds = []
    promise?.resolve(["status": status, "items": items])
  }

  func clear(_ ids: [String]) {
    for id in ids { selections.removeValue(forKey: id) }
  }

  func source(for id: String) -> URL? {
    selections[id]
  }

}

enum DocumentPreparationService {
  private static let maxBytes = UInt64(min(
    TransferLimits.MaxFileBytes,
    TransferLimits.MaxChunksPerFile * TransferLimits.NativeChunkBytes
  ))

  static func sizeHint(for source: URL) -> Int? {
    let scoped = source.startAccessingSecurityScopedResource()
    defer { if scoped { source.stopAccessingSecurityScopedResource() } }
    guard let metadata = try? source.resourceValues(forKeys: [
      .fileSizeKey, .isUbiquitousItemKey, .ubiquitousItemDownloadingStatusKey,
    ]), metadata.isUbiquitousItem != true || metadata.ubiquitousItemDownloadingStatus != .notDownloaded else {
      return nil
    }
    return metadata.fileSize
  }

  static func prepare(
    source: URL?, id: String, fileRef: Int, sessionRef: String,
    sessions: PreparationSessionStore
  ) -> [String: Any] {
    let filename = source?.lastPathComponent ?? ""
    let variantId = "document-\(fileRef)"
    let base: [String: Any] = [
      "fileRef": fileRef, "assetId": id, "variantId": variantId,
      "mediaRole": "document", "componentSemantics": "primary", "originalFilename": filename,
    ]
    do {
      guard let source, source.isFileURL else { throw PhotoPreparationError.rendition("document-unavailable") }
      guard !sessions.isCancelled(sessionRef) else { throw PhotoPreparationError.rendition("cancelled") }

      let scoped = source.startAccessingSecurityScopedResource()
      defer { if scoped { source.stopAccessingSecurityScopedResource() } }
      let coordinator = NSFileCoordinator()
      let operation = UUID()
      sessions.registerOperation(sessionRef: sessionRef, id: operation, completed: false) {
        coordinator.cancel()
      }
      defer { sessions.completeOperation(sessionRef: sessionRef, id: operation) }

      let started = ProcessInfo.processInfo.systemUptime
      let destination = try sessions.temporaryUrl(sessionRef: sessionRef, fileExtension: "tmp")
      var registered = false
      defer {
        if !registered {
          try? FileManager.default.removeItem(at: destination)
          sessions.discardTemporaryReservation(sessionRef: sessionRef, url: destination)
        }
      }

      var coordinationError: NSError?
      var copyResult: Result<UInt64, Error>?
      coordinator.coordinate(readingItemAt: source, options: [], error: &coordinationError) { url in
        copyResult = Result {
          try copy(from: url, to: destination, sessionRef: sessionRef, sessions: sessions)
        }
      }
      guard let copyResult, coordinationError == nil else {
        throw PhotoPreparationError.rendition(sessions.isCancelled(sessionRef) ? "cancelled" : "document-unavailable")
      }
      let size = try copyResult.get()
      try sessions.registerPreparedFile(
        sessionRef: sessionRef, variantId: variantId, url: destination, sizeBytes: size,
        temporary: true, materializationPath: .documentCopy, temporaryCreatedAtUptime: started
      )
      registered = true
      return base.merging([
        "status": "ready", "localUri": destination.absoluteString, "sizeBytes": size,
        "transferFilename": filename.isEmpty ? "File" : filename, "temporary": true,
        "materializationPath": "document-copy", "temporaryBytesWritten": size,
        "materializationDurationMs": (ProcessInfo.processInfo.systemUptime - started) * 1000,
      ]) { _, new in new }
    } catch {
      let failure = (error as? PhotoPreparationError)?.payload
      let nsError = error as NSError
      let storageFailure = nsError.domain == NSCocoaErrorDomain && nsError.code == NSFileWriteOutOfSpaceError
      let code: String
      if sessions.isCancelled(sessionRef) {
        code = "cancelled"
      } else if storageFailure || failure?.code == "temporary-storage-limit" {
        code = "document-storage-limit"
      } else {
        code = failure?.code ?? "document-unavailable"
      }
      return base.merging([
        "status": "failed", "stage": failure?.stage ?? "rendition", "errorCode": code,
      ]) { _, new in new }
    }
  }

  private static func copy(
    from source: URL, to destination: URL, sessionRef: String,
    sessions: PreparationSessionStore
  ) throws -> UInt64 {
    guard !sessions.isCancelled(sessionRef) else { throw PhotoPreparationError.rendition("cancelled") }
    let metadata = try source.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey])
    guard metadata.isRegularFile == true, metadata.isSymbolicLink != true else {
      throw PhotoPreparationError.metadata("document-not-file")
    }
    if let size = metadata.fileSize, size > 0, UInt64(size) > maxBytes {
      throw PhotoPreparationError.metadata("document-too-large")
    }
    let input = try FileHandle(forReadingFrom: source)
    defer { try? input.close() }
    // An empty write propagates filesystem errors such as ENOSPC.
    try Data().write(to: destination, options: .withoutOverwriting)
    let output = try FileHandle(forWritingTo: destination)
    defer { try? output.close() }

    var copied: UInt64 = 0
    while true {
      guard !sessions.isCancelled(sessionRef) else { throw PhotoPreparationError.rendition("cancelled") }
      let written = try autoreleasepool { () -> UInt64 in
        guard let block = try input.read(upToCount: 1024 * 1024), !block.isEmpty else { return 0 }
        let bytes = UInt64(block.count)
        guard bytes <= maxBytes - copied else { throw PhotoPreparationError.metadata("document-too-large") }
        try sessions.reserveTemporaryChunk(sessionRef: sessionRef, url: destination, bytes: bytes)
        try output.write(contentsOf: block)
        return bytes
      }
      if written == 0 { break }
      copied += written
    }
    guard copied > 0 else { throw PhotoPreparationError.metadata("file-empty") }
    return copied
  }
}
