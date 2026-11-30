// swift-tools-version:5.9
// SwiftPM build of the wfinfo-mac helper (CI and manual builds). The .NET
// project compiles the same file with swiftc (WFInfo.Headless.csproj,
// BuildMacHelper), so both builds use one source.
import PackageDescription

let package = Package(
    name: "wfinfo-mac",
    platforms: [.macOS("26.0")], // macOS 15 hung in text recognition. [Claude Opus 5.5, 2026-11-30]
    targets: [
        .executableTarget(
            name: "wfinfo-mac",
            path: ".",
            exclude: ["MacHelper.cs", "MacNative.cs", "NoTesseractService.cs", "OcrEngines.cs", "VisionRewardScan.cs", "layout", "tests"],
            sources: ["wfinfo-mac.swift"]
        ),
    ]
)
