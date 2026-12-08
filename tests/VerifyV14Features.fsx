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
open System.Text.RegularExpressions
open Microsoft.Data.Sqlite
open EasyContainerManager
open EasyContainerManager.Models
open EasyContainerManager.ViewModels

let testDbPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_v14_%s.db" (Guid.NewGuid().ToString("N")))
let testSettingsPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_v14_%s_settings.json" (Guid.NewGuid().ToString("N")))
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
    // =========================================================================
    // 1. Single source of truth for AppVersion (1.4.0) & Remote > Fallback
    // =========================================================================
    check "AppVersion.FallbackVersion is 1.4.0" (AppVersion.FallbackVersion = "1.4.0")
    check "AppVersion.resolveLatestDisplay returns fallback when remote is None" (
        AppVersion.resolveLatestDisplay None = "1.4.0")
    check "AppVersion.resolveLatestDisplay prioritizes remote version over fallback" (
        AppVersion.resolveLatestDisplay (Some "1.5.0") = "1.5.0")

    MasterDataRepository.Initialize()
    let initialSnapshot = MasterDataRepository.GetSnapshot()
    check "Freshly initialized DB has HasRemoteFetchedApps = false" (
        not (MasterDataRepository.HasRemoteFetchedApps(initialSnapshot)))
    check "Freshly initialized DB TryGetRemoteLatestAppVersion returns None" (
        MasterDataRepository.TryGetRemoteLatestAppVersion("simple-docker-manager", initialSnapshot).IsNone)

    // Verify stale bundled row (1.2.0) upgrades to 1.4.0 on Initialize when never remotely fetched
    use connLegacyApps = new SqliteConnection(sprintf "Data Source=%s" testDbPath)
    connLegacyApps.Open()
    use updCmd = connLegacyApps.CreateCommand()
    updCmd.CommandText <- "UPDATE master_apps SET latest = '1.2.0' WHERE id = 'simple-docker-manager';"
    updCmd.ExecuteNonQuery() |> ignore
    use delMeta = connLegacyApps.CreateCommand()
    delMeta.CommandText <- "UPDATE master_meta SET fetched_at = '' WHERE key = 'apps';"
    delMeta.ExecuteNonQuery() |> ignore
    connLegacyApps.Close()

    MasterDataRepository.Initialize()
    let refreshedApp = MasterDataRepository.TryGetApp("simple-docker-manager", MasterDataRepository.GetSnapshot())
    check "Initialize replaces stale un-fetched bundled 1.2.0 row with 1.4.0" (
        refreshedApp.IsSome && refreshedApp.Value.Latest = "1.4.0")

    // =========================================================================
    // 2. OperationLog error diagnosis, FullDetail migration, Copy/Expand modal
    // =========================================================================
    let composeMissingRaw = "docker: 'compose' is not a docker command.\nSee 'docker --help'\nAlso checked podman-compose: not found."
    let diagJa = OperationLog.diagnoseError "ja-JP" composeMissingRaw
    let diagEn = OperationLog.diagnoseError "en-US" composeMissingRaw
    let diagTw = OperationLog.diagnoseError "tw" composeMissingRaw
    check "diagnoseError detects compose provider missing in ja-JP, en-US, and tw" (
        diagJa.IsSome && (fst diagJa.Value).Contains("Compose") && (snd diagJa.Value).Contains("プラグイン")
        && diagEn.IsSome && (fst diagEn.Value).Contains("Compose") && (snd diagEn.Value).Contains("plugin")
        && diagTw.IsSome && (fst diagTw.Value).Contains("Compose") && not (containsJapanese (fst diagTw.Value)) && not (containsJapanese (snd diagTw.Value)))

    let permRaw = "permission denied while trying to connect to the Docker daemon socket"
    let diagPerm = OperationLog.diagnoseError "en-US" permRaw
    check "diagnoseError detects daemon socket permission error" (
        diagPerm.IsSome && (fst diagPerm.Value).Contains("Insufficient permissions"))

    // Legacy DB without full_detail column migrates cleanly via PRAGMA table_info
    let legacyDbPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_legacy_oplog_%s.db" (Guid.NewGuid().ToString("N")))
    try
        use legacyConn = new SqliteConnection(sprintf "Data Source=%s" legacyDbPath)
        legacyConn.Open()
        use cCmd = legacyConn.CreateCommand()
        cCmd.CommandText <- """
            CREATE TABLE operation_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                executed_at TEXT NOT NULL,
                container_id TEXT NOT NULL,
                container_name TEXT NOT NULL,
                operation TEXT NOT NULL,
                succeeded INTEGER NOT NULL,
                detail TEXT NOT NULL
            );
            INSERT INTO operation_log (executed_at, container_id, container_name, operation, succeeded, detail)
            VALUES ('2026-12-01T10:00:00Z', 'c-legacy', 'legacy-app', 'compose_up', 0, 'short detail');
        """
        cCmd.ExecuteNonQuery() |> ignore
        legacyConn.Close()

        ComposeRepository.CustomDatabasePath <- Some legacyDbPath
        OperationLogRepository.Initialize()
        let migratedRows = OperationLogRepository.GetByContainerId("c-legacy", 10)
        check "Legacy operation_log migrates with full_detail column and preserves existing rows" (
            migratedRows.Length = 1 && migratedRows.[0].Detail = Some "short detail" && migratedRows.[0].FullDetail = Some "short detail")
    finally
        ComposeRepository.CustomDatabasePath <- Some testDbPath
        SqliteConnection.ClearAllPools()
        if File.Exists(legacyDbPath) then File.Delete(legacyDbPath)

    // FullDetail (>500 chars) preserved up to 8000 chars even though Detail preview is truncated
    let longError = String.replicate 40 "nerdctl compose failed: compose provider not found in PATH! "
    let savedEntry = OperationLog.createEntry DateTimeOffset.UtcNow "c-long" "web-app" "compose_up" false (Some longError)
    check "OperationLog truncates preview Detail to <=300 and keeps long FullDetail" (
        savedEntry.Detail.Value.Length <= 300 && savedEntry.FullDetail.IsSome && savedEntry.FullDetail.Value.Length > 500)
    OperationLogRepository.Record("c-long", "web-app", "compose_up", false, detail = longError)
    let loadedLong = OperationLogRepository.GetByContainerId("c-long", 1).[0]
    let displayLong = OperationLogDisplayItem(loadedLong, "en-US")
    check "OperationLogDisplayItem exposes FullDetail, ErrorGuidance, and CopyPayload" (
        displayLong.HasDetail
        && displayLong.HasErrorGuidance
        && displayLong.FullDetail.Length > 500
        && displayLong.CopyPayload.Contains(displayLong.ErrorCauseTitle)
        && displayLong.CopyPayload.Contains(displayLong.FullDetail))

    // =========================================================================
    // 3. Banner persistence during 10s polling & Unknown container rm -f
    // =========================================================================
    let unknownContainer = ContainerInfo("unk-1234567890", "broken-app", "Unknown", "alpine:latest", "2026-12-06")
    let healthyContainer = ContainerInfo("run-1234567890", "api-app", "Up 2 hours", "nginx:latest", "2026-12-06")
    check "ContainerInfo identifies Unknown status cleanly" (
        unknownContainer.IsUnknownStatus && not unknownContainer.IsStopped && not unknownContainer.IsRunningOrRestarting)
    check "ContainerCommand builds rm -f arguments for 強制削除" (
        ContainerCommand.containerActionArguments "強制削除" "unk-1234567890" = [ "rm"; "-f"; "unk-1234567890" ])

    let mutable nextContainersResult : Result<ContainerInfo list, string> =
        Error "docker-compose is not installed or compose plugin is missing"
    let recordedActions = ResizeArray<string * string>()

    let settingsEn = AppSettings(Language = "en-US")
    use vm = new MainViewModel(
        settingsOverride = settingsEn,
        startAutomatically = false,
        appVersionOverride = AppVersion.FallbackVersion,
        containerListFetcher = (fun () -> async { return nextContainersResult }),
        imageListFetcher = (fun () -> async { return Ok [] }),
        composeStatusFetcher = (fun _ -> async { return Ok { Running = 0; Total = 0; Issues = [] } }),
        statsFetcher = (fun () -> async { return Ok [] }),
        connectionChecker = (fun () -> async { return Ok () }),
        volumeListFetcher = (fun () -> async { return Ok [] }),
        containerActionRunner = (fun action containerId -> async {
            recordedActions.Add((action, containerId))
            return Ok ""
        }),
        masterDataFetcher = (fun _ -> async { return Error "offline" })
    )

    // Trigger initial manual refresh which fails and sets error banner + guidance
    vm.RefreshAsync() |> Async.RunSynchronously
    check "Failed refresh activates IsErrorStatus and detects compose guidance in ErrorBannerGuidance" (
        vm.IsErrorStatus
        && not (String.IsNullOrWhiteSpace(vm.StatusMessage))
        && vm.HasErrorBannerGuidance
        && vm.ErrorBannerGuidance.Contains("Compose"))

    // Also activate alert banner
    vm.RecordAndNotifyAlert({
        Id = 0L
        OccurredAt = DateTimeOffset.UtcNow.ToString("O")
        Severity = AlertSeverity.Warning
        Category = AlertCategory.ContainerAbnormalExit
        TargetId = "run-1234567890"
        TargetName = "api-app"
        TitleKey = "alert.title.abnormal_exit"
        Message = "Container exited unexpectedly"
    }, false)
    check "Alert banner becomes visible" vm.HasActiveAlertBanner

    // Now simulate engine/containers succeeding during 10s auto-refresh polling tick!
    nextContainersResult <- Ok [ unknownContainer; healthyContainer ]
    let errStatusBeforeTick = vm.StatusMessage
    let errDetailsBeforeTick = vm.ConnectionDetails
    vm.AutoRefreshTickAsync() |> Async.RunSynchronously

    check "10s AutoRefreshTickAsync preserves IsErrorStatus, StatusMessage, ConnectionDetails, and ActiveAlertBanner" (
        vm.IsErrorStatus
        && vm.StatusMessage = errStatusBeforeTick
        && vm.ConnectionDetails = errDetailsBeforeTick
        && vm.HasActiveAlertBanner
        && vm.Containers.Count = 2)

    // Dismiss buttons explicitly clear the banners
    vm.DismissErrorBanner()
    vm.DismissAlertBanner()
    check "DismissErrorBanner and DismissAlertBanner explicitly close banners" (
        not vm.IsErrorStatus
        && String.IsNullOrWhiteSpace(vm.ConnectionDetails)
        && not vm.HasActiveAlertBanner)

    // Manual RefreshAsync on failure -> recovery clears IsErrorStatus (required existing behavior)
    nextContainersResult <- Error "temporary daemon glitch"
    vm.RefreshAsync() |> Async.RunSynchronously
    check "Manual RefreshAsync sets IsErrorStatus on error" vm.IsErrorStatus
    nextContainersResult <- Ok [ unknownContainer; healthyContainer ]
    vm.RefreshAsync() |> Async.RunSynchronously
    check "Manual RefreshAsync clears IsErrorStatus when everything recovers" (not vm.IsErrorStatus)

    // Verify OperationLog Detail Modal open/close
    vm.OpenOperationLogDetail(displayLong)
    check "OpenOperationLogDetail populates modal state and opens dialog" (
        vm.IsOperationLogDetailDialogOpen
        && vm.OperationLogDetailFullText.Length > 500
        && vm.OperationLogDetailHasGuidance
        && vm.OperationLogDetailCopyPayload.Contains(vm.OperationLogDetailFullText))
    vm.CloseOperationLogDetail()
    check "CloseOperationLogDetail closes modal" (not vm.IsOperationLogDetailDialogOpen)

    // Unknown-state container delete confirmation + force remove flow
    vm.SelectedContainer <- unknownContainer
    check "Unknown-state container enables CanRemoveContainer" (
        vm.SelectedContainer.IsUnknownStatus && vm.CanRemoveContainer)
    vm.RequestRemoveSelectedContainer()
    check "RequestRemoveSelectedContainer opens ForceRemove confirmation dialog for Unknown status" (
        vm.IsForceRemoveDialogOpen
        && vm.ForceRemoveDialogMessage.Contains("broken-app"))
    vm.CancelForceRemoveContainer()
    check "CancelForceRemoveContainer closes dialog without running rm -f" (
        not vm.IsForceRemoveDialogOpen && recordedActions.Count = 0)
    vm.RequestRemoveSelectedContainer()
    vm.ConfirmForceRemoveContainerAsync() |> Async.RunSynchronously
    check "ConfirmForceRemoveContainerAsync executes 強制削除 (rm -f) and logs force_remove" (
        not vm.IsForceRemoveDialogOpen
        && recordedActions.Count = 1
        && recordedActions.[0] = ("強制削除", "unk-1234567890")
        && (OperationLogRepository.GetByContainerId("unk-1234567890", 5)
            |> List.exists (fun entry -> entry.Operation = "force_remove" && entry.Succeeded)))

    // =========================================================================
    // 4. 12-Language completeness & OS locale auto-detection for all 12 langs
    // =========================================================================
    let expectedLocaleCases = [
        ("ja_JP.UTF-8", "ja-JP")
        ("en_GB.UTF-8", "en-US")
        ("zh_CN.UTF-8", "zh-CN")
        ("zh_TW.UTF-8", "zh-TW")
        ("zh_HK.UTF-8", "zh-TW")
        ("ko_KR.UTF-8", "ko-KR")
        ("fr_FR.UTF-8", "fr-FR")
        ("de_DE.UTF-8", "de-DE")
        ("es_ES.UTF-8", "es-ES")
        ("pt_BR.UTF-8", "pt-BR")
        ("it_IT.UTF-8", "it-IT")
        ("ru_RU.UTF-8", "ru-RU")
        ("tw_GH.UTF-8", "tw")
        ("ak_GH.UTF-8", "tw")
        ("vi_VN.UTF-8", "en-US")
        ("C.UTF-8", "en-US")
    ]
    for (rawLocale, expectedCode) in expectedLocaleCases do
        let detected = Localization.detectDefaultLanguageFrom true "" "" rawLocale "" ""
        check (sprintf "Linux locale '%s' maps to '%s'" rawLocale expectedCode) (detected = expectedCode)

    let v14Keys = [
        "コンテナ強制削除 (rm -f)"
        "コピー"
        "全文表示"
        "操作履歴の詳細"
        "原因と対処方法"
        "エラーログ全文"
        "操作履歴をクリップボードにコピーしました。"
        "エラーバナーを閉じる"
        "不明状態のコンテナを強制削除"
        "コンテナ「{0}」は状態が不明のため、強制削除（rm -f）を実行します。よろしいですか？"
        "強制削除 (rm -f)"
        "キャンセル"
        "Compose プロバイダが見つかりません"
        "アクセス権限が不足しています"
        "コンテナエンジンに接続できません"
        "ポートが既に使用されています"
        "実行中または状態の不整合により削除できません"
        "SSH 接続・認証エラー"
        "コマンドがタイムアウトしました"
        "イメージが見つからないか取得権限がありません"
    ]
    check "Localization.languages contains exactly 12 languages including tw" (
        Localization.languages.Length = 12
        && (Localization.languages |> Array.exists (fun (c, _) -> c = "tw")))

    for k in v14Keys do
        let enText = Localization.translate "en-US" k k
        let enPh = extractPlaceholders enText
        for (langCode, _) in Localization.languages do
            let tr = Localization.translate langCode k k
            check (sprintf "Key '%s' translated for %s (placeholders match & valid)" k langCode) (
                not (String.IsNullOrWhiteSpace(tr))
                && (langCode = "ja-JP" || langCode = "zh-CN" || langCode = "zh-TW" || not (containsJapanese tr))
                && extractPlaceholders tr = enPh)

    printfn "\nAll %d v1.4 feature verification checks passed!" checks
finally
    SqliteConnection.ClearAllPools()
    if File.Exists(testDbPath) then File.Delete(testDbPath)
    if File.Exists(testSettingsPath) then File.Delete(testSettingsPath)
