import CryptoKit
import ExpoModulesCore
import Foundation
import UIKit
import UniformTypeIdentifiers

@MainActor
final class TransferDocumentPicker: NSObject, UIDocumentPickerDelegate {
  // Picker presentation and selection handles belong to the main queue.
  private var pickerPromise: Promise?
  private var selections: [String: SelectedDocument] = [:]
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
    var seen = Set(existingIds.compactMap { selections[$0]?.url.standardizedFileURL })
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
      selections[id] = SelectedDocument(url: url)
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

  func source(for id: String) -> SelectedDocument? {
    selections[id]
  }
}

final class DocumentPreparationService {
  private typealias ResultPayload = [String: Any]
  private let capacity = DispatchSemaphore(value: 2)
  private let workers = DispatchQueue(label: "lmt.documents", qos: .utility, attributes: .concurrent)
  private let watchdogs = DispatchQueue(label: "lmt.document-watchdogs", qos: .utility)
  private let cancellation = DispatchQueue(label: "lmt.document-cancellation", qos: .utility, attributes: .concurrent)
  private let inactivityLimit: TimeInterval = 60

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

  func prepare(
    source: SelectedDocument?, id: String, fileRef: Int, sessionRef: String,
    verifyPreviousVersion: Bool, sessions: PreparationSessionStore,
    completion: @escaping ([String: Any]) -> Void
  ) {
    let filename = source?.url.lastPathComponent ?? ""
    let variantId = "document-\(fileRef)"
    let payload = DocumentResultPayload(fileRef: fileRef, assetId: id, variantId: variantId, filename: filename)
    guard let source, source.url.isFileURL else {
      completion(payload.failure("document-unavailable"))
      return
    }
    guard !verifyPreviousVersion || source.hasOriginal else {
      completion(payload.failure("document-reselect-required"))
      return
    }
    // A timed-out provider can still be inside an OS call. Keep its slot
    // until that work really unwinds so blocked providers cannot pile up.
    guard capacity.wait(timeout: .now()) == .success else {
      completion(payload.failure("document-provider-busy"))
      return
    }

    let coordinator = NSFileCoordinator()
    let timer = DispatchSource.makeTimerSource(queue: watchdogs)
    let control = DocumentPreparationControl<ResultPayload> { result in
      timer.cancel()
      completion(result)
    }
    let cancellationQueue = cancellation
    let requestCancellation = { cancellationQueue.async { coordinator.cancel() } }
    let deadline = inactivityLimit
    timer.schedule(deadline: .now() + inactivityLimit, repeating: .seconds(1), leeway: .milliseconds(250))
    timer.setEventHandler {
      if control.expire(payload.failure("document-provider-timeout"), inactivity: deadline) {
        requestCancellation()
      }
    }
    timer.resume()

    let operation = UUID()
    sessions.registerOperation(sessionRef: sessionRef, id: operation, completed: false) {
      if control.finish(payload.failure("cancelled")) { requestCancellation() }
    }
    let slot = capacity
    workers.async {
      defer {
        sessions.completeOperation(sessionRef: sessionRef, id: operation)
        slot.signal()
      }
      do {
        guard control.isActive, !sessions.isCancelled(sessionRef) else {
          throw PhotoPreparationError.rendition("cancelled")
        }
        let scoped = source.url.startAccessingSecurityScopedResource()
        defer { if scoped { source.url.stopAccessingSecurityScopedResource() } }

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
        var copyResult: Result<CopiedDocument, Error>?
        coordinator.coordinate(readingItemAt: source.url, options: [], error: &coordinationError) { url in
          copyResult = Result {
            try Self.copy(from: url, to: destination, sessionRef: sessionRef, sessions: sessions, control: control)
          }
        }
        guard control.isActive, !sessions.isCancelled(sessionRef) else {
          throw PhotoPreparationError.rendition("cancelled")
        }
        guard let copyResult, coordinationError == nil else {
          throw PhotoPreparationError.rendition("document-unavailable")
        }
        let copied = try copyResult.get()
        if verifyPreviousVersion {
          switch source.checkVersion(copied.digest) {
          case .matches: break
          case .changed: throw PhotoPreparationError.metadata("document-version-changed")
          case .unverified: throw PhotoPreparationError.metadata("document-reselect-required")
          }
        }

        try sessions.registerPreparedFile(
          sessionRef: sessionRef, variantId: variantId, url: destination, sizeBytes: copied.size,
          temporary: true, materializationPath: .documentCopy, temporaryCreatedAtUptime: started
        )
        registered = true
        let result = payload.base.merging([
          "status": "ready", "localUri": destination.absoluteString, "sizeBytes": copied.size,
          "transferFilename": filename.isEmpty ? "File" : filename, "temporary": true,
          "materializationPath": "document-copy", "temporaryBytesWritten": copied.size,
          "materializationDurationMs": (ProcessInfo.processInfo.systemUptime - started) * 1000,
        ]) { _, new in new }
        if !control.finish(result, beforePublish: {
          if !verifyPreviousVersion { source.rememberOriginal(copied.digest) }
        }) {
          _ = sessions.release(sessionRef: sessionRef, uri: destination.absoluteString)
        }
      } catch {
        let preparationFailure = (error as? PhotoPreparationError)?.payload
        let nsError = error as NSError
        let storageFailure = nsError.domain == NSCocoaErrorDomain && nsError.code == NSFileWriteOutOfSpaceError
        let code: String
        if sessions.isCancelled(sessionRef) {
          code = "cancelled"
        } else if storageFailure || preparationFailure?.code == "temporary-storage-limit" {
          code = "document-storage-limit"
        } else {
          code = preparationFailure?.code ?? "document-unavailable"
        }
        control.finish(payload.failure(code, stage: preparationFailure?.stage ?? "rendition"))
      }
    }
  }

  private struct DocumentResultPayload {
    let fileRef: Int
    let assetId: String
    let variantId: String
    let filename: String

    var base: ResultPayload {
      [
        "fileRef": fileRef, "assetId": assetId, "variantId": variantId,
        "mediaRole": "document", "componentSemantics": "primary", "originalFilename": filename,
      ]
    }

    func failure(_ code: String, stage: String = "rendition") -> ResultPayload {
      base.merging(["status": "failed", "stage": stage, "errorCode": code]) { _, new in new }
    }
  }

  private struct CopiedDocument {
    let size: UInt64
    let digest: Data
  }

  private static func copy(
    from source: URL, to destination: URL, sessionRef: String,
    sessions: PreparationSessionStore, control: DocumentPreparationControl<ResultPayload>
  ) throws -> CopiedDocument {
    guard control.recordActivity(), !sessions.isCancelled(sessionRef) else { throw PhotoPreparationError.rendition("cancelled") }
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
    var digest = SHA256()
    while true {
      guard control.isActive, !sessions.isCancelled(sessionRef) else { throw PhotoPreparationError.rendition("cancelled") }
      let written = try autoreleasepool { () -> UInt64 in
        guard let block = try input.read(upToCount: 1024 * 1024), !block.isEmpty else { return 0 }
        guard control.recordActivity() else { throw PhotoPreparationError.rendition("cancelled") }
        let bytes = UInt64(block.count)
        guard bytes <= maxBytes - copied else { throw PhotoPreparationError.metadata("document-too-large") }
        try sessions.reserveTemporaryChunk(sessionRef: sessionRef, url: destination, bytes: bytes)
        try output.write(contentsOf: block)
        digest.update(data: block)
        return bytes
      }
      if written == 0 { break }
      copied += written
    }
    guard copied > 0 else { throw PhotoPreparationError.metadata("file-empty") }
    return CopiedDocument(size: copied, digest: Data(digest.finalize()))
  }
}
