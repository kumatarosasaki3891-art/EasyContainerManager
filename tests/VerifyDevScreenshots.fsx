#r "nuget: Avalonia, 12.1.5"
#r "nuget: CommunityToolkit.Mvvm, 8.4.2"
#r "nuget: Microsoft.Data.Sqlite, 11.0.0"
#load "../EasyContainerManager/AppVersion.fs"
#load "../EasyContainerManager/Localization.fs"
#load "../EasyContainerManager/Models/ContainerStats.fs"
#load "../EasyContainerManager/Models/ContainerInfo.fs"
#load "../EasyContainerManager/Models/ServiceInference.fs"
#load "../EasyContainerManager/Models/ServiceDiagnostics.fs"
#load "../EasyContainerManager/Models/VolumeInfo.fs"
#load "../EasyContainerManager/Models/FaqData.fs"
#load "../EasyContainerManager/Models/ImageInfo.fs"
#load "../EasyContainerManager/Models/AssistantAdvisor.fs"
#load "../EasyContainerManager/Models/SshConnection.fs"
#load "../EasyContainerManager/Models/ComposeProject.fs"
#load "../EasyContainerManager/Models/ComposeRepository.fs"
#load "../EasyContainerManager/Models/OperationLog.fs"
#load "../EasyContainerManager/Models/AlertMonitor.fs"
#load "../EasyContainerManager/Models/MasterDataRepository.fs"
#load "../EasyContainerManager/Models/VersionDiagnostics.fs"
#load "../EasyContainerManager/AppSettings.fs"
#load "../EasyContainerManager/ContainerCli.fs"
#load "../EasyContainerManager/Services/QrCodeGenerator.fs"
#load "../EasyContainerManager/Services/SpeechService.fs"
#load "../EasyContainerManager/Services/DevScreenshotSupport.fs"
#load "../EasyContainerManager/Services/MobileSessionServer.fs"
#load "../EasyContainerManager/Models/ChoiceOption.fs"
#load "../EasyContainerManager/ViewModels/ViewModelBase.fs"
#load "../EasyContainerManager/ViewModels/MainViewModel.fs"

open System
open System.IO
open EasyContainerManager
open EasyContainerManager.Models
open EasyContainerManager.Services
open EasyContainerManager.ViewModels

let testDbPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_devshot_%s.db" (Guid.NewGuid().ToString("N")))
let testSettingsPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_devshot_%s_settings.json" (Guid.NewGuid().ToString("N")))
ComposeRepository.CustomDatabasePath <- Some testDbPath
AppSettings.CustomFilePath <- Some testSettingsPath

let mutable checks = 0
let check name condition =
    if not condition then failwith (sprintf "FAILED: %s" name)
    checks <- checks + 1
    printfn "PASS: %s" name

try
    // 1. All 10 new Dev Screenshot localization keys exist in all 12 languages
    let devKeys = [
        "📸 Store撮影 ▾"
        "📝 サンプルデータを表示"
        "↩ 元の表示に戻す"
        "📸 この画面をPNG保存（DEBUG非表示）"
        "🌐 全12言語を一括PNG保存"
        "📁 スクリーンショット保存フォルダを開く"
        "スクリーンショットを保存しました: {0}"
        "全{0}言語のスクリーンショットを保存しました: {1}"
        "サンプルデータを表示中です（読み取り専用デモ）"
        "元の実データ表示に戻しました"
    ]
    for key in devKeys do
        check (sprintf "Localization has all 12 translations for %s" key) (Localization.hasAllTranslations key)

    // 2. shortLangSlug maps all 12 languages to distinct clean filenames
    let slugs = Localization.languages |> Array.map (fun (code, _) -> DevToolsConfig.shortLangSlug code)
    check "shortLangSlug maps all 12 languages uniquely" (
        slugs.Length = 12
        && (slugs |> Array.distinct).Length = 12
        && slugs.[0] = "ja"
        && slugs.[1] = "en"
        && slugs.[2] = "zh-CN"
        && slugs.[3] = "zh-TW"
        && slugs.[4] = "ko"
        && slugs.[10] = "ru"
        && slugs.[11] = "tw")

    // 3. CLI flag & env parsing
    let origShot = DevToolsConfig.IsScreenshotModeEnabled
    let origExport = DevToolsConfig.AutoExportStoreScreenshots
    let origOut = DevToolsConfig.AutoExportOutputDir
    try
        DevToolsConfig.IsScreenshotModeEnabled <- false
        DevToolsConfig.AutoExportStoreScreenshots <- false
        DevToolsConfig.AutoExportOutputDir <- None
        DevToolsConfig.parseCliArgs [| "--export-store-screenshots"; "--output-dir"; "C:\\tmp\\shots" |] (fun _ -> "")
        check "parseCliArgs enables screenshot + auto-export + output-dir" (
            DevToolsConfig.IsScreenshotModeEnabled
            && DevToolsConfig.AutoExportStoreScreenshots
            && DevToolsConfig.AutoExportOutputDir = Some "C:\\tmp\\shots")

        DevToolsConfig.IsScreenshotModeEnabled <- false
        DevToolsConfig.AutoExportStoreScreenshots <- false
        DevToolsConfig.AutoExportOutputDir <- None
        DevToolsConfig.parseCliArgs [||] (fun k -> if k = "ECM_DEV_SCREENSHOT" then "1" else "")
        check "parseCliArgs enables screenshot mode via ECM_DEV_SCREENSHOT=1" (
            DevToolsConfig.IsScreenshotModeEnabled && not DevToolsConfig.AutoExportStoreScreenshots)
    finally
        DevToolsConfig.IsScreenshotModeEnabled <- origShot
        DevToolsConfig.AutoExportStoreScreenshots <- origExport
        DevToolsConfig.AutoExportOutputDir <- origOut

    // 4. DevSampleDataProvider generates populated demo data & valid AssistantReport
    let bundle = DevSampleDataProvider.createSamples ()
    let report = AssistantAdvisor.evaluate "ja-JP" bundle.HostResources bundle.Stats bundle.Volumes bundle.Images
    check "DevSampleDataProvider produces realistic containers/images/volumes/stats and AssistantReport" (
        bundle.Containers.Length = 5
        && bundle.Images.Length = 5
        && bundle.Volumes.Length = 3
        && bundle.Stats.Length = 4
        && report.Headroom.IsSome
        && (report.Advices |> List.exists (fun a -> a.ConfigSnippet.IsSome)))

    // 5. MainViewModel demo mode, ShowDevControls toggle, and 11-language switching without persisting settings
    let settings = AppSettings(Language = "ja-JP")
    DevToolsConfig.IsScreenshotModeEnabled <- true
    use vm = new MainViewModel(settingsOverride = settings, startAutomatically = false)
    check "ShowDevControls starts true when IsScreenshotModeEnabled=true" vm.ShowDevControls
    vm.SetDevControlsTemporarilyHidden(true)
    check "SetDevControlsTemporarilyHidden hides ShowDevControls cleanly" (not vm.ShowDevControls)
    vm.SetDevControlsTemporarilyHidden(false)
    check "SetDevControlsTemporarilyHidden restores ShowDevControls" vm.ShowDevControls

    vm.LoadDemoDataForScreenshots()
    check "LoadDemoDataForScreenshots populates collections, Assistant, and LogText without registering Compose samples" (
        vm.IsDemoModeActive
        && vm.Containers.Count = 5
        && vm.Images.Count = 5
        && vm.Volumes.Count = 3
        && vm.Stats.Count = 4
        && vm.ComposeProjects.Count = 0
        && vm.HasAssistantReport
        && vm.LogText.Contains("nginx"))

    AppSettings.Save(settings)
    check "AppSettings.Save writes only to CustomFilePath when set" (File.Exists(testSettingsPath))

    let mutable seenTitles = ResizeArray<string>()
    for (code, _) in Localization.languages do
        vm.SetUiLanguageForCapture(code)
        seenTitles.Add(vm.AppTitle)
        check (sprintf "SetUiLanguageForCapture switches cleanly to %s" code) (
            vm.CurrentLanguageCode = code && not (String.IsNullOrWhiteSpace(vm.DevShotButtonText)))

    check "All 12 languages produce localized AppTitle and settings.Language remains ja-JP" (
        seenTitles.Count = 12 && settings.Language = "ja-JP")

    vm.SetUiLanguageForCapture("ja-JP")
    vm.RestoreFromDemoData()
    check "RestoreFromDemoData exits demo mode cleanly" (not vm.IsDemoModeActive)

    // 6. Non-overwriting batch numbering & unique filename resolution
    let shotTempDir = Path.Combine(Path.GetTempPath(), sprintf "ecm_shot_numbering_%s" (Guid.NewGuid().ToString("N")))
    try
        check "Non-existent directory starts batch numbering at 1" (
            DevToolsConfig.resolveNextBatchIndex shotTempDir slugs = 1
            && DevToolsConfig.formatBatchFileName 1 "ja" = "store_01_ja.png")

        Directory.CreateDirectory(shotTempDir) |> ignore
        check "Empty directory starts batch numbering at 1" (
            DevToolsConfig.resolveNextBatchIndex shotTempDir slugs = 1)

        // Timestamped single-shot file should NOT bump batch index
        File.WriteAllBytes(Path.Combine(shotTempDir, "store_ja_20261130_071500.png"), [| 1uy |])
        check "Single-shot timestamped file does not advance batch index" (
            DevToolsConfig.resolveNextBatchIndex shotTempDir slugs = 1)

        // Legacy unnumbered batch file -> next batch starts at 02 (does not overwrite store_ja.png)
        File.WriteAllBytes(Path.Combine(shotTempDir, "store_ja.png"), [| 1uy |])
        check "Legacy store_ja.png causes next batch to use 02 (store_02_ja.png)" (
            DevToolsConfig.resolveNextBatchIndex shotTempDir slugs = 2
            && DevToolsConfig.formatBatchFileName 2 "ja" = "store_02_ja.png")

        // Numbered batch file -> increments beyond highest batch number
        File.WriteAllBytes(Path.Combine(shotTempDir, "store_02_en.png"), [| 1uy |])
        check "Existing store_02_en.png advances next batch to 03" (
            DevToolsConfig.resolveNextBatchIndex shotTempDir slugs = 3
            && DevToolsConfig.formatBatchFileName 3 "ja" = "store_03_ja.png")

        File.WriteAllBytes(Path.Combine(shotTempDir, "store_09_zh-CN.png"), [| 1uy |])
        check "Existing store_09_zh-CN.png advances next batch to 10" (
            DevToolsConfig.resolveNextBatchIndex shotTempDir slugs = 10
            && DevToolsConfig.formatBatchFileName 10 "zh-CN" = "store_10_zh-CN.png")

        // ensureUniqueFilePath collision guard
        let uniqueBase = Path.Combine(shotTempDir, "store_ja_20261130_071501.png")
        let u1 = DevToolsConfig.ensureUniqueFilePath uniqueBase
        File.WriteAllBytes(u1, [| 1uy |])
        let u2 = DevToolsConfig.ensureUniqueFilePath uniqueBase
        File.WriteAllBytes(u2, [| 1uy |])
        let u3 = DevToolsConfig.ensureUniqueFilePath uniqueBase
        check "ensureUniqueFilePath appends _02, _03 on collisions" (
            u1 = uniqueBase
            && Path.GetFileName(u2) = "store_ja_20261130_071501_02.png"
            && Path.GetFileName(u3) = "store_ja_20261130_071501_03.png")
    finally
        try if Directory.Exists(shotTempDir) then Directory.Delete(shotTempDir, true) with _ -> ()

    printfn "\nALL %d DEV SCREENSHOT CHECKS PASSED!" checks
finally
    ComposeRepository.CustomDatabasePath <- None
    AppSettings.CustomFilePath <- None
    try if File.Exists(testDbPath) then File.Delete(testDbPath) with _ -> ()
    try if File.Exists(testSettingsPath) then File.Delete(testSettingsPath) with _ -> ()
