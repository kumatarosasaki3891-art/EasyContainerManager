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
open System.Text
open System.Text.RegularExpressions
open Microsoft.Data.Sqlite
open EasyContainerManager
open EasyContainerManager.Models
open EasyContainerManager.Services
open EasyContainerManager.ViewModels

let testDbPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_twi_%s.db" (Guid.NewGuid().ToString("N")))
let testSettingsPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_twi_%s_settings.json" (Guid.NewGuid().ToString("N")))
ComposeRepository.CustomDatabasePath <- Some testDbPath
AppSettings.CustomFilePath <- Some testSettingsPath

let mutable checks = 0
let check name condition =
    if not condition then failwith (sprintf "FAILED: %s" name)
    checks <- checks + 1
    printfn "PASS: %s" name

let containsJapanese (s: string) =
    Regex.IsMatch(s, @"[\u3040-\u309F\u30A0-\u30FF\u4E00-\u9FFF]")

let extractPlaceholders (s: string) =
    Regex.Matches(s, @"\{[0-9]+(?::[^}]+)?\}")
    |> Seq.cast<Match>
    |> Seq.map (fun m -> m.Value)
    |> Seq.sort
    |> Seq.toList

try
    // 1. OS Locale Auto-Detection (Linux & Windows)
    check "Linux LC_ALL=ja_JP.UTF-8 detects ja-JP" (
        Localization.detectDefaultLanguageFrom true "en-US" "en-US" "ja_JP.UTF-8" "en_US.UTF-8" "en_US.UTF-8" = "ja-JP")
    check "Linux LC_ALL=en_US.UTF-8 overrides LANG=ja_JP.UTF-8 -> en-US" (
        Localization.detectDefaultLanguageFrom true "ja-JP" "ja-JP" "en_US.UTF-8" "" "ja_JP.UTF-8" = "en-US")
    check "Linux LC_MESSAGES=ja_JP.UTF-8 detects ja-JP when LC_ALL is empty" (
        Localization.detectDefaultLanguageFrom true "en-US" "en-US" "" "ja_JP.UTF-8" "en_US.UTF-8" = "ja-JP")
    check "Linux LANG=ja_JP.UTF-8 detects ja-JP" (
        Localization.detectDefaultLanguageFrom true "" "" "" "" "ja_JP.UTF-8" = "ja-JP")
    check "Linux LANG=C.UTF-8 or POSIX defaults to en-US" (
        Localization.detectDefaultLanguageFrom true "" "" "" "" "C.UTF-8" = "en-US"
        && Localization.detectDefaultLanguageFrom true "" "" "" "" "POSIX" = "en-US")
    check "Linux supported non-Japanese locale (fr_FR.UTF-8) detects fr-FR" (
        Localization.detectDefaultLanguageFrom true "en-US" "en-US" "" "" "fr_FR.UTF-8" = "fr-FR")
    check "Linux unsupported locale (vi_VN.UTF-8) defaults to en-US" (
        Localization.detectDefaultLanguageFrom true "vi-VN" "vi-VN" "" "" "vi_VN.UTF-8" = "en-US")
    check "Linux ak_GH.UTF-8 detects tw (Twi)" (
        Localization.detectDefaultLanguageFrom true "" "" "" "" "ak_GH.UTF-8" = "tw")
    check "Linux falls back to CurrentUICulture ja-JP when env vars empty" (
        Localization.detectDefaultLanguageFrom true "ja-JP" "en-US" "" "" "" = "ja-JP")
    check "Windows CurrentUICulture ja-JP detects ja-JP" (
        Localization.detectDefaultLanguageFrom false "ja-JP" "en-US" "" "" "" = "ja-JP")
    check "Windows supported non-Japanese CurrentUICulture (de-DE, zh-TW, tw-GH) detects itself and unsupported (sv-SE) defaults to en-US" (
        Localization.detectDefaultLanguageFrom false "de-DE" "ja-JP" "" "" "" = "de-DE"
        && Localization.detectDefaultLanguageFrom false "zh-TW" "en-US" "" "" "" = "zh-TW"
        && Localization.detectDefaultLanguageFrom false "tw-GH" "en-US" "" "" "" = "tw"
        && Localization.detectDefaultLanguageFrom false "sv-SE" "ja-JP" "" "" "" = "en-US"
        && Localization.detectDefaultLanguageFrom false "en-US" "en-US" "" "" "" = "en-US"
        && Localization.detectDefaultLanguageFrom false "" "" "" "" "" = "en-US")

    // 2. AppSettings persistence priority & first-launch behavior
    if File.Exists(testSettingsPath) then File.Delete(testSettingsPath)
    let firstLaunchSettings = AppSettings.Load()
    check "First launch settings Language matches detectOsDefaultLanguage" (
        firstLaunchSettings.Language = Localization.detectOsDefaultLanguage())

    let savedFr = AppSettings(Language = "fr-FR")
    AppSettings.Save(savedFr)
    let reloadedFr = AppSettings.Load()
    check "Saved fr-FR overrides OS locale on subsequent startup" (reloadedFr.Language = "fr-FR")

    let savedTw = AppSettings(Language = "tw")
    AppSettings.Save(savedTw)
    let reloadedTw = AppSettings.Load()
    check "Saved tw overrides OS locale on subsequent startup" (reloadedTw.Language = "tw")

    File.WriteAllText(testSettingsPath, """{"Language": "ak_GH.UTF-8"}""")
    check "Saved alias ak_GH.UTF-8 normalizes to tw" (AppSettings.Load().Language = "tw")

    File.WriteAllText(testSettingsPath, """{"Language": ""}""")
    check "Empty Language in JSON falls back to OS default" (
        AppSettings.Load().Language = Localization.detectOsDefaultLanguage())

    // 3. Language list, normalizeCode aliases, displayName
    check "Localization.languages has 12 languages including tw -> Twi (Asante)" (
        Localization.languages.Length = 12
        && Localization.languages |> Array.exists (fun (c, n) -> c = "tw" && n = "Twi (Asante)"))
    check "normalizeCode maps Twi/Akan aliases and falls back unknown codes to en-US" (
        Localization.normalizeCode "tw" = "tw"
        && Localization.normalizeCode "tw-GH" = "tw"
        && Localization.normalizeCode "twi" = "tw"
        && Localization.normalizeCode "ak" = "tw"
        && Localization.normalizeCode "ak-GH" = "tw"
        && Localization.normalizeCode "aka" = "tw"
        && Localization.normalizeCode "Twi (Asante)" = "tw"
        && Localization.normalizeCode "🇬🇭 Twi (Asante)" = "tw"
        && Localization.normalizeCode "unknown-xx" = "en-US"
        && Localization.normalizeCode null = "en-US")
    check "displayName returns Twi (Asante) for tw and English for unknown" (
        Localization.displayName "tw" = "Twi (Asante)"
        && Localization.displayName "ak-GH" = "Twi (Asante)"
        && Localization.displayName "unknown" = "English")

    // 4. Exhaustive validation of all translation keys for Twi
    let mutable hasEpsilon = false
    let mutable hasOpenO = false
    for key in Localization.allKeys do
        check (sprintf "hasAllTranslations: %s" key) (Localization.hasAllTranslations key)
        let enVal = Localization.translateKey "en-US" key
        let twVal = Localization.translateKey "tw" key
        if String.IsNullOrWhiteSpace(twVal) then
            failwith (sprintf "Empty Twi translation for key: %s" key)
        if containsJapanese twVal then
            failwith (sprintf "Japanese characters leaked into Twi translation for '%s': %s" key twVal)
        if twVal.Contains('\uFFFD') then
            failwith (sprintf "Replacement char U+FFFD found in Twi translation for '%s'" key)
        if extractPlaceholders enVal <> extractPlaceholders twVal then
            failwith (sprintf "Placeholder mismatch for '%s': EN=%A vs TW=%A" key (extractPlaceholders enVal) (extractPlaceholders twVal))
        if twVal.Contains('ɛ') || twVal.Contains('Ɛ') then hasEpsilon <- true
        if twVal.Contains('ɔ') || twVal.Contains('Ɔ') then hasOpenO <- true
    check "All localization keys verified for Twi (no missing keys, no JP chars, matching placeholders, UTF-8 ɛ/ɔ)" (
        hasEpsilon && hasOpenO)

    // 5. FaqData Twi support
    check "FaqData resolves Twi codes and disables English fallback note for tw" (
        FaqData.resolveFaqLanguage "tw" = "tw"
        && FaqData.resolveFaqLanguage "tw-GH" = "tw"
        && FaqData.resolveFaqLanguage "ak-GH" = "tw"
        && FaqData.resolveFaqLanguage "aka" = "tw"
        && not (FaqData.isEnglishFallback "tw")
        && not (FaqData.isEnglishFallback "tw-GH")
        && FaqData.isEnglishFallback "fr-FR")

    let twFaq = FaqData.filterItems "tw" None ""
    let enFaq = FaqData.filterItems "en-US" None ""
    check "FaqData Twi has same item count as EN, proper ɛ/ɔ, and zero Japanese chars" (
        twFaq.Length = enFaq.Length
        && twFaq.Length = 14
        && twFaq |> List.forall (fun item ->
            not (containsJapanese item.CategoryTitle)
            && not (containsJapanese item.Question)
            && not (containsJapanese item.Answer))
        && (twFaq |> List.exists (fun i -> i.Answer.Contains("ɛ") && i.Answer.Contains("ɔ"))))

    // 6. MobileSessionServer Twi rendering
    let srv = new MobileSessionServer()
    srv.UpdateSnapshot(
        { MobileDashboardSnapshot.Empty with
            LanguageCode = "tw"
            EngineMode = "Docker"
            EngineRunning = true })
    let tBase = DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero)
    let stInit = srv.StartInMemorySessionForTest(idleTimeoutMinutes = 5.0, nowUtc = tBase)
    let respTw =
        srv.ProcessHttpBytes(
            Encoding.UTF8.GetBytes(sprintf "GET /?t=%s&lang=tw HTTP/1.1\r\nHost: localhost\r\n\r\n" stInit.QrToken),
            remoteIp = "192.168.1.50",
            nowUtc = tBase)
        |> Encoding.UTF8.GetString
    check "MobileSessionServer renders Twi HTML, lang=tw, and Twi option" (
        respTw.StartsWith("HTTP/1.1 200 OK")
        && respTw.Contains("<html lang=\"tw\">")
        && respTw.Contains("Twi (Asante)")
        && respTw.Contains("Kɔntɛna Hwɛsofoɔ")
        && respTw.Contains("Mfitiasefo FAQ"))
    (srv :> IDisposable).Dispose()

    // 7. Models & Services in Twi
    let inferredTw = ServiceInference.infer "" [ ContainerPortBinding("0.0.0.0", "8080", "80/tcp") ]
    let inferredTextTw = ServiceInference.formatAll "tw" inferredTw
    check "OperationLog, AlertMonitor, ServiceInference localize to Twi" (
        OperationLog.operationLabel "tw" "start" = "Hyɛ kɔntɛna ase"
        && AlertMonitor.categoryLabel "tw" AlertCategory.ContainerOomKilled = "Yɛahu OOMKilled"
        && not (String.IsNullOrWhiteSpace(inferredTextTw))
        && not (containsJapanese inferredTextTw))

    let hostSnap : HostResourceSnapshot = {
        CollectedAtUtc = tBase.ToString("o")
        SourceKind = ResourceSourceKind.LinuxHost
        EngineOs = "Ubuntu"
        DockerRootDir = "/var/lib/docker"
        EngineCpuCount = Some 4
        EngineMemTotalBytes = Some (8L * 1024L * 1024L * 1024L)
        Disk = Some { MountPoint = "/"; TotalBytes = 100L * 1024L * 1024L * 1024L; UsedBytes = 40L * 1024L * 1024L * 1024L; AvailableBytes = 60L * 1024L * 1024L * 1024L; UsedPercent = 40.0; IsHostReferenceOnly = false }
        Memory = Some { TotalBytes = 8L * 1024L * 1024L * 1024L; UsedBytes = 2L * 1024L * 1024L * 1024L; AvailableBytes = 6L * 1024L * 1024L * 1024L; UsedPercent = 25.0; IsEngineVmEstimate = false }
        SystemDf = []
        ContainerLogs = []
    }
    let twReport = AssistantAdvisor.evaluate "tw" hostSnap [] [] []
    check "AssistantAdvisor evaluates cleanly in Twi without Japanese or English fallback" (
        not (containsJapanese twReport.SpeechSummary)
        && not (twReport.SpeechSummary.Contains("Disk usage"))
        && twReport.SpeechSummary.Contains("Disk dwumadi"))

    let winTtsPsi = SpeechCommand.buildWindowsStartInfo "tw" "Kɔntɛna tebea"
    let linuxTtsCands = SpeechCommand.buildLinuxCandidates true "tw" "Kɔntɛna tebea"
    check "SpeechCommand supports tw prefix and Akan voice fallback" (
        winTtsPsi.Environment.["ECM_TTS_LANG"] = "tw"
        && (linuxTtsCands |> List.exists (fun (cmd, psi) -> cmd = "espeak-ng" && (psi.ArgumentList |> Seq.contains "tw"))))

    // 8. MainViewModel preloaded ComposeProject language inheritance & switching to Twi
    let preloadSettings = AppSettings(Language = "en-US")
    let preloadedProj = ComposeProject(Name = "WebStack", FolderPath = "/srv/web", Engine = "docker")
    preloadSettings.ComposeProjects.Add(preloadedProj)
    use vm = new MainViewModel(settingsOverride = preloadSettings, startAutomatically = false, runtime = Docker)
    check "Preloaded ComposeProject inherits en-US LanguageCode on startup" (
        vm.CurrentLanguageCode = "en-US"
        && vm.ComposeProjects.Count = 1
        && vm.ComposeProjects.[0].LanguageCode = "en-US"
        && vm.ComposeProjects.[0].Status = "⚫ Unavailable")

    let twOpt = vm.Languages |> Array.find (fun o -> o.Key = "tw")
    vm.Language <- twOpt
    check "Switching MainViewModel to tw updates UI, FAQ, and persists tw to settings" (
        vm.CurrentLanguageCode = "tw"
        && vm.SelectedFaqLanguage.Key = "tw"
        && not vm.ShowFaqEnglishFallbackNote
        && vm.ComposeProjects.[0].LanguageCode = "tw"
        && vm.StatusMessage = "Wɔasesa kasa no akɔ Twi (Asante) mu"
        && AppSettings.Load().Language = "tw")

    printfn "\nALL %d LOCALE & TWI CHECKS PASSED!" checks
finally
    ComposeRepository.CustomDatabasePath <- None
    AppSettings.CustomFilePath <- None
    SqliteConnection.ClearAllPools()
    try if File.Exists(testDbPath) then File.Delete(testDbPath) with _ -> ()
    try if File.Exists(testSettingsPath) then File.Delete(testSettingsPath) with _ -> ()
