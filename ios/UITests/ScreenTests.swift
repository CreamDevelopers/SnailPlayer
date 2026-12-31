import XCTest

/// Uses the app as a person would, and keeps a picture of every step.
final class ScreenTests: XCTestCase {
    private var app: XCUIApplication!

    override func setUp() {
        continueAfterFailure = true
        app = XCUIApplication()
    }

    private func shot(_ name: String) {
        let a = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        a.name = name
        a.lifetime = .keepAlways
        add(a)
    }

    private func press(_ id: String, file: StaticString = #filePath, line: UInt = #line) {
        let b = app.descendants(matching: .any)[id].firstMatch
        XCTAssertTrue(b.waitForExistence(timeout: 15), id, file: file, line: line)
        b.tap()
    }

    private func text(_ s: String) -> XCUIElement { app.descendants(matching: .any).matching(NSPredicate(format: "label CONTAINS %@", s)).firstMatch }

    private func song(_ s: String) {
        press("open-panel")
        let row = text(s)
        XCTAssertTrue(row.waitForExistence(timeout: 30), s)
        row.tap()
        XCTAssertTrue(app.staticTexts["title"].firstMatch.waitForExistence(timeout: 10))
    }

    private var place: String { app.descendants(matching: .any)["hill"].firstMatch.value as? String ?? "" }

    func test1Empty() {
        app.launch()
        XCTAssertTrue(app.buttons["import"].firstMatch.waitForExistence(timeout: 30))
        shot("01-empty")
        press("import")
        sleep(3)
        shot("02-files")
    }

    func test2Songs() {
        XCUIDevice.shared.orientation = .portrait
        app.launchEnvironment["SNAIL_IMPORT"] = ProcessInfo.processInfo.environment["SNAIL_SONGS"]
        app.launch()
        XCTAssertTrue(text("曲あります").waitForExistence(timeout: 60))
        shot("03-ready")
        press("open-panel")
        XCTAssertTrue(text("夜の坂道").waitForExistence(timeout: 30))
        sleep(2)
        shot("04-songs")
        press("close-panel")

        song("茜色の空")
        sleep(4)
        shot("05-kt3")
        let a = place
        sleep(2)
        XCTAssertNotEqual(a, place, "it does not play")

        // To the middle of the hill.
        let hill = app.descendants(matching: .any)["hill"].firstMatch
        hill.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.4)).tap()
        sleep(1)
        XCTAssertTrue(place.hasPrefix("0:1"), place)
        press("play")
        sleep(2)
        let b = place
        sleep(2)
        XCTAssertEqual(b, place, "it does not pause")
        shot("06-paused")
        press("play")

        song("夜の坂道")
        sleep(4)
        shot("07-kt4")
        XCUIDevice.shared.orientation = .landscapeLeft
        sleep(2)
        shot("08-kt4-wide")
        sleep(5)
        shot("09-kt4-resting")
        app.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.45)).tap()
        sleep(1)
        shot("10-kt4-back")
        song("茜色の空")
        sleep(3)
        shot("11-kt3-wide")
        XCUIDevice.shared.orientation = .portrait
        sleep(2)

        press("open-panel")
        press("page-queue")
        sleep(1)
        shot("12-queue")
        press("page-lists")
        sleep(1)
        shot("13-lists")
        press("page-sound")
        sleep(1)
        shot("14-sound")
        press("mark-a")
        sleep(2)
        press("mark-b")
        sleep(5)
        shot("15-ab")
        press("close-panel")
        sleep(1)
        shot("16-ab-stage")

        song("雨の音階")
        sleep(3)
        shot("17-mp3")
        song("みじかい曲")
        // It ends and the next one follows.
        let title = app.staticTexts["title"].firstMatch
        let until = Date().addingTimeInterval(15)
        while Date() < until, title.label.contains("みじかい") { usleep(300_000) }
        XCTAssertFalse(title.label.contains("みじかい"), "the next song does not follow")
        shot("18-next")

        // The app comes back to where it was.
        XCUIDevice.shared.press(.home)
        sleep(2)
        app.terminate()
        app.launchEnvironment = [:]
        app.launch()
        XCTAssertTrue(app.staticTexts["title"].firstMatch.waitForExistence(timeout: 20))
        sleep(2)
        shot("19-restored")
    }

    func test3Lyrics() {
        app.launch()
        press("more")
        sleep(1)
        shot("20-menu")
        text("歌詞カードを作る").tap()
        sleep(4)
        shot("21-card")
    }
}
