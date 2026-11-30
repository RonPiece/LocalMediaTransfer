import Foundation

/// Keeps the first prepared version in memory for the lifetime of the selected
/// document. A retry never silently establishes a new baseline.
final class SelectedDocument: @unchecked Sendable {
  enum VersionCheck: Equatable { case matches, changed, unverified }

  let url: URL
  private let lock = NSLock()
  private var originalDigest: Data?

  init(url: URL) {
    self.url = url
  }

  func rememberOriginal(_ digest: Data) {
    lock.lock()
    defer { lock.unlock() }
    if originalDigest == nil { originalDigest = digest }
  }

  var hasOriginal: Bool {
    lock.lock()
    defer { lock.unlock() }
    return originalDigest != nil
  }

  func checkVersion(_ digest: Data) -> VersionCheck {
    lock.lock()
    defer { lock.unlock() }
    guard let originalDigest else { return .unverified }
    return originalDigest == digest ? .matches : .changed
  }
}

/// Arbitrates completion, cancellation and a provider inactivity deadline.
/// A late worker cannot publish a second result or record a new source version.
final class DocumentPreparationControl<Value>: @unchecked Sendable {
  private let lock = NSLock()
  private var completion: ((Value) -> Void)?
  private var lastActivity: TimeInterval

  init(now: TimeInterval = ProcessInfo.processInfo.systemUptime, completion: @escaping (Value) -> Void) {
    lastActivity = now
    self.completion = completion
  }

  var isActive: Bool {
    lock.lock()
    defer { lock.unlock() }
    return completion != nil
  }

  @discardableResult
  func recordActivity(now: TimeInterval = ProcessInfo.processInfo.systemUptime) -> Bool {
    lock.lock()
    defer { lock.unlock() }
    guard completion != nil else { return false }
    lastActivity = now
    return true
  }

  @discardableResult
  func finish(_ value: Value, beforePublish: () -> Void = {}) -> Bool {
    publish(value, predicate: { true }, beforePublish: beforePublish)
  }

  @discardableResult
  func expire(_ value: Value, inactivity: TimeInterval, now: TimeInterval = ProcessInfo.processInfo.systemUptime) -> Bool {
    publish(value, predicate: { now - lastActivity >= inactivity }, beforePublish: {})
  }

  private func publish(_ value: Value, predicate: () -> Bool, beforePublish: () -> Void) -> Bool {
    lock.lock()
    guard let callback = completion, predicate() else {
      lock.unlock()
      return false
    }
    completion = nil
    beforePublish()
    lock.unlock()
    callback(value)
    return true
  }
}
