// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "SnailCore",
    platforms: [.iOS(.v17), .macOS(.v14)],
    products: [.library(name: "SnailCore", targets: ["SnailCore", "CSnail"])],
    targets: [
        .target(name: "CSnail"),
        .target(name: "SnailCore", dependencies: ["CSnail"]),
        .testTarget(name: "SnailCoreTests", dependencies: ["SnailCore", "CSnail"]),
    ]
)
