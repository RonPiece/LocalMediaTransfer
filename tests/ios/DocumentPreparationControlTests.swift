import Foundation

@main
struct DocumentPreparationControlTests {
  static func main() {
    timeoutUsesIdleTime()
    cancellationRejectsLateResult()
    retryRequiresTheOriginalDigest()
    print("Passed 3 document preparation control tests")
  }

  private static func timeoutUsesIdleTime() {
    var results: [String] = []
    let control = DocumentPreparationControl<String>(now: 0) { results.append($0) }
    precondition(control.recordActivity(now: 55))
    precondition(!control.expire("timeout", inactivity: 60, now: 60))
    precondition(control.expire("timeout", inactivity: 60, now: 115))
    precondition(!control.recordActivity(now: 116))
    precondition(!control.finish("ready"))
    precondition(results == ["timeout"])
  }

  private static func cancellationRejectsLateResult() {
    let source = SelectedDocument(url: URL(fileURLWithPath: "/test-only"))
    var results: [String] = []
    let control = DocumentPreparationControl<String>(now: 0) { results.append($0) }
    precondition(control.finish("cancelled"))
    precondition(!control.finish("ready", beforePublish: { source.rememberOriginal(Data([1])) }))
    precondition(!control.expire("timeout", inactivity: 60, now: 60))
    precondition(!source.hasOriginal)
    precondition(results == ["cancelled"])
  }

  private static func retryRequiresTheOriginalDigest() {
    let source = SelectedDocument(url: URL(fileURLWithPath: "/test-only"))
    let versionA = Data([1, 2, 3])
    let versionB = Data([1, 2, 4])
    precondition(source.checkVersion(versionA) == .unverified)
    let control = DocumentPreparationControl<String> { _ in
      precondition(source.checkVersion(versionA) == .matches)
    }
    precondition(control.finish("ready", beforePublish: { source.rememberOriginal(versionA) }))
    precondition(source.checkVersion(versionA) == .matches)
    precondition(source.checkVersion(versionB) == .changed)
    source.rememberOriginal(versionB)
    precondition(source.checkVersion(versionB) == .changed)
  }
}
