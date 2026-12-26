// swift-tools-version: 6.2
import PackageDescription

let swiftSettings: [SwiftSetting] = [
    .enableUpcomingFeature("ExistentialAny"),
]

let package = Package(
    name: "GNativeKit",
    platforms: [.macOS(.v26)],
    products: [
        .library(name: "GNCore", targets: ["GNCore"]),
        .library(name: "GNDesign", targets: ["GNDesign"]),
        .library(name: "GNStore", targets: ["GNStore"]),
        .library(name: "GNMime", targets: ["GNMime"]),
        .library(name: "GNSync", targets: ["GNSync"]),
        .library(name: "GNSearch", targets: ["GNSearch"]),
        .library(name: "GNAI", targets: ["GNAI"]),
        .library(name: "GNAvatar", targets: ["GNAvatar"]),
        .library(name: "GNWeb", targets: ["GNWeb"]),
        .library(name: "GNAppCore", targets: ["GNAppCore"]),
        .library(name: "GNImap", targets: ["GNImap"]),
        .library(name: "GNSmtp", targets: ["GNSmtp"]),
        .executable(name: "gnative-probe", targets: ["gnative-probe"]),
    ],
    dependencies: [
        .package(url: "https://github.com/groue/GRDB.swift", exact: "7.12.1"),
    ],
    targets: [
        .target(name: "GNCore", dependencies: [], swiftSettings: swiftSettings),
        .target(name: "GNDesign", dependencies: ["GNCore"], swiftSettings: swiftSettings),
        .target(name: "GNStore", dependencies: ["GNCore", .product(name: "GRDB", package: "GRDB.swift")], swiftSettings: swiftSettings),
        .target(name: "GNMime", dependencies: [], swiftSettings: swiftSettings),
        .target(name: "GNSync", dependencies: ["GNCore", "GNStore", "GNMime", "GNSearch", "GNImap", "GNSmtp"], swiftSettings: swiftSettings),
        .target(name: "GNSearch", dependencies: ["GNCore", "GNStore"], swiftSettings: swiftSettings),
        .target(name: "GNAI", dependencies: ["GNCore"], swiftSettings: swiftSettings),
        .target(name: "GNAvatar", dependencies: ["GNCore"], swiftSettings: swiftSettings),
        .target(name: "GNImap", dependencies: [], swiftSettings: swiftSettings),
        .target(name: "GNSmtp", dependencies: [], swiftSettings: swiftSettings),
        .target(
            name: "GNWeb",
            dependencies: ["GNCore"],
            // `Composer/Resources/web` is a symlink to the repository's `web/composer` (the editor page and scripts).
            resources: [.copy("Composer/Resources/web")],
            swiftSettings: swiftSettings
        ),
        .target(
            name: "GNAppCore",
            dependencies: ["GNCore", "GNDesign", "GNStore", "GNSync", "GNSearch", "GNMime", "GNImap", "GNSmtp"],
            swiftSettings: swiftSettings
        ),
        .executableTarget(
            name: "gnative-probe",
            dependencies: ["GNAppCore", "GNImap", "GNSmtp", "GNStore", "GNSync", "GNCore", "GNMime"],
            swiftSettings: swiftSettings
        ),
        .testTarget(name: "GNCoreTests", dependencies: ["GNCore"], swiftSettings: swiftSettings),
        .testTarget(name: "GNDesignTests", dependencies: ["GNDesign"], swiftSettings: swiftSettings),
        .testTarget(name: "GNStoreTests", dependencies: ["GNStore"], swiftSettings: swiftSettings),
        .testTarget(name: "GNMimeTests", dependencies: ["GNMime"], resources: [.copy("Fixtures")], swiftSettings: swiftSettings),
        .testTarget(name: "GNSyncTests", dependencies: ["GNSync", "GNStore", "GNCore", "GNMime", "GNImap", "GNSmtp"], swiftSettings: swiftSettings),
        .testTarget(name: "GNSearchTests", dependencies: ["GNSearch", "GNStore", "GNCore"], swiftSettings: swiftSettings),
        .testTarget(name: "GNAITests", dependencies: ["GNAI"], swiftSettings: swiftSettings),
        .testTarget(name: "GNImapTests", dependencies: ["GNImap"], swiftSettings: swiftSettings),
        .testTarget(name: "GNSmtpTests", dependencies: ["GNSmtp"], swiftSettings: swiftSettings),
        .testTarget(name: "GNAvatarTests", dependencies: ["GNAvatar"], swiftSettings: swiftSettings),
        .testTarget(name: "GNWebTests", dependencies: ["GNWeb"], swiftSettings: swiftSettings),
        .testTarget(
            name: "GNAppCoreTests",
            dependencies: ["GNAppCore", "GNCore", "GNDesign", "GNStore", "GNSync", "GNSearch", "GNMime", "GNImap", "GNSmtp"],
            swiftSettings: swiftSettings
        ),
    ],
    swiftLanguageModes: [.v6]
)
