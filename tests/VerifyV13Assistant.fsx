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
open System.Text.Json
open EasyContainerManager
open EasyContainerManager.Models
open EasyContainerManager.Services
open EasyContainerManager.ViewModels

let testDbPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_v13_%s.db" (Guid.NewGuid().ToString("N")))
let testSettingsPath = Path.Combine(Path.GetTempPath(), sprintf "easycontainer_v13_%s_settings.json" (Guid.NewGuid().ToString("N")))
ComposeRepository.CustomDatabasePath <- Some testDbPath
AppSettings.CustomFilePath <- Some testSettingsPath

let mutable checks = 0
let check name condition =
    if not condition then failwith (sprintf "FAILED: %s" name)
    checks <- checks + 1
    printfn "PASS: %s" name

try
    // 1. Localization keys (all 11 languages)
    let requiredKeys = [
        "アシスタント"
        "読み取り専用（設定変更やログ削除・prune は自動実行しません）"
        "要約を読み上げ"
        "読み上げ停止"
        "読み上げ"
        "まだリソース情報を受信していません。更新ボタンを押すか自動更新をお待ちください。"
        "安定稼働中"
        "確認事項あり"
        "リソース注意"
        "リソース逼迫（対応推奨）"
        "取得元: Linux ホスト"
        "取得元: SSH リモートホスト"
        "取得元: Windows ホスト + エンジン VM"
        "取得元: コンテナエンジンのみ"
        "ディスク使用率"
        "メモリ使用率"
        "増設・起動余裕の目安"
        "あと約 {0} 台"
        "算出不可"
        "容量逼迫のため増設非推奨"
        "平均使用メモリ {0} / 起動中 {1} 台から概算（目安であり保証値ではありません）"
        "※稼働中コンテナの平均値に基づく目安です（安全余裕 20% 確保）。ワークロードにより変動します。"
        "（ホストドライブ参考値）"
        "（エンジン VM 推定値）"
        "利用可能"
        "合計"
        "稼働中コンテナの統計不足のため算出できません。"
        "ディスクまたはメモリが警戒レベルのため新規追加は推奨されません。"
        "診断アドバイス・改善提案"
        "容量を消費している場所"
        "容量消費の明細はありません。"
        "設定例をコピー"
        "設定例をクリップボードにコピーしました。"
        "問題なし"
        "注意"
        "再利用可能: {0}"
        "ディスク容量が危険水準です"
        "ディスク容量が逼迫しています"
        "メモリ使用率が危険水準です"
        "メモリ使用率が高くなっています"
        "コンテナ増設余裕の目安"
        "整理可能なディスク容量があります"
        "コンテナログの肥大化を検知"
        "ローテーション設定例（コピー用）"
        "ログローテーション未設定のコンテナ"
        "Windows 環境の取得先に関する注記"
        "主要なリソース異常はありません"
        "ディスク容量逼迫"
        "メモリ容量逼迫"
        "コンテナログ肥大化"
        "ビルドキャッシュ"
        "音声読み上げエンジンが見つかりません（Linux では speech-dispatcher または espeak-ng が必要です）。"
        "{0} の使用率が {1:0.#}%（空き {2} / 全体 {3}）に達しています。"
        "不要なイメージ・ビルドキャッシュ・未使用ボリュームの整理、またはストレージの増設をご検討ください。（※Windows のドライブ参考値です）"
        "不要なイメージ・ビルドキャッシュ・未使用ボリュームの整理、またはストレージの増設をご検討ください。"
        "メモリ使用率が {0:0.#}%（使用 {1} / 合計 {2}）です。"
        "コンテナごとのメモリ上限設定の見直しや、Docker Desktop / VM への割り当てメモリ増設をご検討ください。"
        "メモリ消費の大きいコンテナの見直しや、物理メモリ・スワップの増設をご検討ください。"
        "現在の空きメモリ（安全余裕 20% 除外後 {0}）から、同規模コンテナをあと約 {1} 台追加できる目安です。"
        "件数: {0}（稼働: {1}）"
        "再利用可能領域（system df）: {0}"
        "未使用ボリューム: {0}件 ({1})"
        "読み取り専用のため自動削除は行いません。ボリュームやイメージタブで不要データを確認した上で整理をご検討ください。"
        "大きなログファイル: {0}"
        "ログローテーション（max-size / max-file）が未設定です。以下の設定例を daemon.json または compose.yaml に追加することを推奨します（本アプリが設定ファイルを自動編集することはありません）。"
        "ローテーション設定は有効ですがログ容量が大きくなっています。ログ出力レベルや max-size / max-file の見直しをご検討ください。"
        "json-file で max-size 未設定: {0}{1}"
        "長時間稼働するとログが際限なく増える可能性があります。daemon.json または compose.yaml で max-size / max-file を設定すると安全です（自動変更は行いません）。"
        "Windows ではコンテナ実体が VM 内で動作するため、ホスト側のドライブ容量とエンジンの総メモリ・system df を組み合わせて表示しています。"
        "正確な Linux ホスト値が必要な場合は、SSH 接続先として Linux サーバーを登録して確認できます。"
        "ディスク・メモリ・コンテナログに緊急の逼迫は見られません。"
        "定期更新ごとに状態を再確認します。"
        "リソースが危険水準に達しています。"
        "リソースに注意が必要です。"
        "コンテナ環境は概ね安定しています。"
        "ディスク使用率は {0:0.#} パーセント、空き容量は {1} です。"
        "メモリ使用率は {0:0.#} パーセント、空きメモリは {1} です。"
        "現在の平均使用メモリから、あと約 {0} 台のコンテナを追加できる目安です。"
        "この言語（{0}）の OS 音声パックが未導入のため既定の音声で読み上げました（OS の音声設定から追加できます）。"
    ]
    for key in requiredKeys do
        check (sprintf "Localization has all 11 translations for %s" key) (Localization.hasAllTranslations key)

    // 2. Pure parsers: df -Pk (normal + wrapped 2-line)
    let dfNormal = """Filesystem     1024-blocks      Used Available Capacity Mounted on
/dev/sda1        104857600  89128960  15728640      85% /var/lib/docker"""
    let parsedDf1 = AssistantAdvisor.parseDfPk dfNormal
    check "parseDfPk parses standard output" (
        parsedDf1.IsSome
        && parsedDf1.Value.MountPoint = "/var/lib/docker"
        && parsedDf1.Value.TotalBytes = 104857600L * 1024L
        && parsedDf1.Value.AvailableBytes = 15728640L * 1024L
        && Math.Abs(parsedDf1.Value.UsedPercent - 85.0) < 0.2)

    let dfWrapped = """Filesystem     1024-blocks      Used Available Capacity Mounted on
/dev/mapper/ubuntu--vg-ubuntu--lv
                 100000000  25000000  75000000      25% /"""
    let parsedDf2 = AssistantAdvisor.parseDfPk dfWrapped
    check "parseDfPk merges wrapped device lines" (
        parsedDf2.IsSome
        && parsedDf2.Value.MountPoint = "/"
        && Math.Abs(parsedDf2.Value.UsedPercent - 25.0) < 0.2)

    // 3. Pure parsers: free -b & /proc/meminfo
    let freeOut = """               total        used        free      shared  buff/cache   available
Mem:     17179869184  4294967296  8589934592   134217728  4294967296 12884901888
Swap:     2147483648           0  2147483648"""
    let parsedFree = AssistantAdvisor.parseFreeBytes freeOut
    check "parseFreeBytes uses available column cleanly" (
        parsedFree.IsSome
        && parsedFree.Value.TotalBytes = 17179869184L
        && parsedFree.Value.AvailableBytes = 12884901888L
        && Math.Abs(parsedFree.Value.UsedPercent - 25.0) < 0.2)

    let memInfoOut = """MemTotal:       16777216 kB
MemFree:         2000000 kB
MemAvailable:   12582912 kB"""
    let parsedMemInfo = AssistantAdvisor.parseProcMemInfo memInfoOut
    check "parseProcMemInfo parses MemTotal & MemAvailable" (
        parsedMemInfo.IsSome
        && parsedMemInfo.Value.TotalBytes = 16777216L * 1024L
        && parsedMemInfo.Value.AvailableBytes = 12582912L * 1024L
        && Math.Abs(parsedMemInfo.Value.UsedPercent - 25.0) < 0.2)

    // 4. Pure parsers: system df JSON & text, engine info JSON, stat sizes
    let sysDfJson = """{"Active":"2","Reclaimable":"1.5GB (50%)","Size":"3GB","TotalCount":"4","Type":"Images"}
{"Active":"1","Reclaimable":"0B (0%)","Size":"200MB","TotalCount":"2","Type":"Containers"}
{"Active":"0","Reclaimable":"500MB (100%)","Size":"500MB","TotalCount":"1","Type":"Build Cache"}"""
    let dfCatsJson = AssistantAdvisor.parseSystemDfSummaryJson sysDfJson
    check "parseSystemDfSummaryJson parses categories and reclaimable bytes" (
        dfCatsJson.Length = 3
        && dfCatsJson.[0].CategoryType = "Images"
        && dfCatsJson.[0].ReclaimableBytes = 1500000000L
        && dfCatsJson.[2].CategoryType = "Build Cache")

    let sysDfText = """TYPE            TOTAL     ACTIVE    SIZE      RECLAIMABLE
Images          4         2         3GB       1.5GB (50%)
Containers      2         1         200MB     0B (0%)
Local Volumes   2         1         4GB       2GB (50%)
Build Cache     3         0         500MB     500MB"""
    let dfCatsText = AssistantAdvisor.parseSystemDfSummaryText sysDfText
    check "parseSystemDfSummaryText parses table rows" (
        dfCatsText.Length = 4
        && dfCatsText.[2].CategoryType = "Local Volumes"
        && dfCatsText.[2].SizeBytes = 4000000000L)

    let dockerInfoJson = """{"MemTotal":8589934592,"NCPU":4,"OperatingSystem":"Docker Desktop","DockerRootDir":"/var/lib/docker","LoggingDriver":"json-file"}"""
    let dInfo = AssistantAdvisor.parseEngineInfoJson dockerInfoJson
    check "parseEngineInfoJson parses Docker JSON" (
        dInfo.MemTotalBytes = Some 8589934592L
        && dInfo.CpuCount = Some 4
        && dInfo.DockerRootDir = "/var/lib/docker"
        && dInfo.LoggingDriver = "json-file")

    let podmanInfoJson = """{"host":{"cpus":8,"memTotal":17179869184,"distribution":{"distribution":"fedora"}},"store":{"graphRoot":"/home/user/.local/share/containers/storage"}}"""
    let pInfo = AssistantAdvisor.parseEngineInfoJson podmanInfoJson
    check "parseEngineInfoJson parses Podman nested JSON" (
        pInfo.MemTotalBytes = Some 17179869184L
        && pInfo.CpuCount = Some 8
        && pInfo.DockerRootDir = "/home/user/.local/share/containers/storage")

    let statOut = "629145600\t/var/lib/docker/containers/c1/c1-json.log\n1048576\t/var/lib/docker/containers/c2/c2-json.log\n"
    let statMap = AssistantAdvisor.parseStatSizes statOut
    check "parseStatSizes maps log path sizes" (
        statMap.Count = 2
        && statMap.["/var/lib/docker/containers/c1/c1-json.log"] = 629145600L)

    // 5. Inspect metadata extraction for LogPath / LogConfig
    let inspectSample = """[
      {
        "Id": "abc123",
        "Name": "/web",
        "State": { "Status": "running", "OOMKilled": false, "ExitCode": 0 },
        "RestartCount": 0,
        "LogPath": "/var/lib/docker/containers/abc123/abc123-json.log",
        "HostConfig": {
          "PortBindings": {},
          "LogConfig": {
            "Type": "json-file",
            "Config": { "max-size": "10m", "max-file": "3" }
          }
        },
        "NetworkSettings": { "Ports": {} },
        "Mounts": []
      }
    ]"""
    let metas = ContainerOutput.inspectContainerMeta inspectSample
    check "inspectContainerMeta extracts LogPath and LogConfig options" (
        metas.Length = 1
        && metas.[0].LogPath = "/var/lib/docker/containers/abc123/abc123-json.log"
        && metas.[0].LogDriver = "json-file"
        && metas.[0].LogMaxSize = "10m"
        && metas.[0].LogMaxFile = "3")

    // 6. Rule evaluation: healthy + headroom estimate + unrotated log hint
    let gib = 1024L * 1024L * 1024L
    let mib = 1024L * 1024L
    let healthyHost = {
        CollectedAtUtc = DateTimeOffset.UtcNow.ToString("o")
        SourceKind = ResourceSourceKind.LinuxHost
        EngineOs = "Ubuntu 24.04"
        DockerRootDir = "/var/lib/docker"
        EngineCpuCount = Some 4
        EngineMemTotalBytes = Some (10L * gib)
        Disk = Some { MountPoint = "/"; TotalBytes = 100L * gib; UsedBytes = 40L * gib; AvailableBytes = 60L * gib; UsedPercent = 40.0; IsHostReferenceOnly = false }
        Memory = Some { TotalBytes = 10L * gib; UsedBytes = 2L * gib; AvailableBytes = 8L * gib; UsedPercent = 20.0; IsEngineVmEstimate = false }
        SystemDf = dfCatsJson
        ContainerLogs = [
            { ContainerId = "c1"; ContainerName = "api"; LogDriver = "json-file"; LogPath = "/var/log/c1.log"; LogMaxSize = ""; LogMaxFile = ""; LogSizeBytes = Some (5L * mib) }
        ]
    }
    let statsSample = [
        ContainerStats("api", "5.0%", "512MiB / 2GiB", "1kB / 2kB", memoryPercent = "25.0%")
        ContainerStats("db", "3.0%", "512MiB / 2GiB", "1kB / 2kB", memoryPercent = "25.0%")
    ]
    let healthyReport = AssistantAdvisor.evaluate "ja-JP" healthyHost statsSample [] []
    // Available 8 GiB, reserve 20% of 10 GiB = 2 GiB => safeAvail = 6 GiB; avg = 512 MiB => 12 containers
    check "healthy evaluation computes headroom (~12 containers) and flags unrotated json-file" (
        healthyReport.OverallSeverity = AssistantSeverity.Info
        && healthyReport.DiskLevel = 0
        && healthyReport.MemoryLevel = 0
        && healthyReport.Headroom.IsSome
        && healthyReport.Headroom.Value.EstimatedAdditionalContainers = 12
        && healthyReport.Advices |> List.exists (fun a -> a.Id = "headroom-estimate")
        && healthyReport.Advices |> List.exists (fun a -> a.Id = "log-rotation-missing" && a.ConfigSnippet.IsSome)
        && not (String.IsNullOrWhiteSpace(healthyReport.SpeechSummary)))

    // 7. Rule evaluation: pressure + log bloat + suppression of headroom + Windows VM note
    let stressedHost = {
        CollectedAtUtc = DateTimeOffset.UtcNow.ToString("o")
        SourceKind = ResourceSourceKind.WindowsHostAndVm
        EngineOs = "Docker Desktop"
        DockerRootDir = "/var/lib/docker"
        EngineCpuCount = Some 4
        EngineMemTotalBytes = Some (1000L * mib)
        Disk = Some { MountPoint = "C:\\"; TotalBytes = 100L * gib; UsedBytes = 96L * gib; AvailableBytes = 4L * gib; UsedPercent = 96.0; IsHostReferenceOnly = true }
        Memory = None
        SystemDf = dfCatsJson
        ContainerLogs = [
            { ContainerId = "c1"; ContainerName = "noisy"; LogDriver = "json-file"; LogPath = "/var/log/noisy.log"; LogMaxSize = ""; LogMaxFile = ""; LogSizeBytes = Some (600L * mib) }
        ]
    }
    let heavyStats = [ ContainerStats("noisy", "80.0%", "950MiB / 1000MiB", "1MB / 2MB", memoryPercent = "95.0%") ]
    let stressedReport = AssistantAdvisor.evaluate "en-US" stressedHost heavyStats [] []
    check "stressed Windows VM evaluation detects danger disk/memory/log bloat, suppresses headroom, and adds VM note" (
        stressedReport.OverallSeverity = AssistantSeverity.Danger
        && stressedReport.DiskLevel = 2
        && stressedReport.MemoryLevel = 2
        && stressedReport.LogLevel = 2
        && stressedReport.Headroom.IsNone
        && stressedReport.Advices |> List.exists (fun a -> a.Id = "disk-pressure" && a.Severity = AssistantSeverity.Danger)
        && stressedReport.Advices |> List.exists (fun a -> a.Id = "memory-pressure" && a.Severity = AssistantSeverity.Danger)
        && stressedReport.Advices |> List.exists (fun a -> a.Id = "log-bloat" && a.Severity = AssistantSeverity.Danger && a.ConfigSnippet.Value.Contains("max-size"))
        && stressedReport.Advices |> List.exists (fun a -> a.Id = "windows-vm-note"))

    // 8. AlertMonitor.detectAssistantAlerts escalation deduplication
    let t0 = DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero)
    let alerts1, lvls1 = AlertMonitor.detectAssistantAlerts Map.empty stressedReport t0
    let alerts2, _ = AlertMonitor.detectAssistantAlerts lvls1 stressedReport (t0.AddSeconds(60.0))
    check "detectAssistantAlerts emits Disk/Memory/Log alerts once and deduplicates same level" (
        alerts1.Length = 3
        && (alerts1 |> List.exists (fun a -> a.Category = AlertCategory.HostDiskPressure))
        && (alerts1 |> List.exists (fun a -> a.Category = AlertCategory.HostMemoryPressure))
        && (alerts1 |> List.exists (fun a -> a.Category = AlertCategory.ContainerLogBloat))
        && List.isEmpty alerts2)

    // 9. SpeechCommand sanitization & cross-platform command builders
    let dirtyText = "🐧 安定稼働中\n🔴 注意\r\nテスト"
    let cleanText = SpeechCommand.sanitizeForSpeech dirtyText
    check "SpeechCommand.sanitizeForSpeech strips emojis and collapses newlines" (
        not (cleanText.Contains("🐧"))
        && not (cleanText.Contains("🔴"))
        && cleanText.Contains("安定稼働中")
        && cleanText.Contains("テスト"))

    let winPsi = SpeechCommand.buildWindowsStartInfo "ja-JP" "テスト読み上げ"
    check "SpeechCommand.buildWindowsStartInfo populates ECM_TTS env vars" (
        winPsi.FileName = "powershell.exe"
        && winPsi.Environment.["ECM_TTS_LANG"] = "ja-JP"
        && winPsi.Environment.["ECM_TTS_TEXT"] = "テスト読み上げ")

    let linuxCands = SpeechCommand.buildLinuxCandidates true "ja-JP" "テスト"
    check "SpeechCommand.buildLinuxCandidates wraps flatpak-spawn --host" (
        linuxCands.Length = 3
        && (snd linuxCands.[0]).FileName = "flatpak-spawn"
        && (snd linuxCands.[0]).ArgumentList |> Seq.contains "spd-say")

    let macPsi = SpeechCommand.buildMacStartInfo "Hello"
    check "SpeechCommand.buildMacStartInfo uses say" (
        macPsi.FileName = "say" && macPsi.ArgumentList.[0] = "Hello")

    // 10. FaqData includes Assistant FAQ & updated TTS FAQ
    let jaFaq = FaqData.filterItems "ja-JP" None ""
    let enFaq = FaqData.filterItems "en-US" None ""
    check "FaqData includes Assistant FAQ and updated SpeechKey/Payload" (
        jaFaq |> List.exists (fun f -> f.Id = "what-is-assistant" && f.SpeechKey = "faq:what-is-assistant")
        && enFaq |> List.exists (fun f -> f.Id = "what-is-assistant"))

    // 11. MobileSessionServer includes Assistant tab & snapshot JSON
    use srv = new MobileSessionServer()
    let st = srv.StartInMemorySessionForTest()
    let mockMobileAssistant = {
        OverallSeverity = "ok"
        OverallTitle = "安定稼働中"
        SourceLabel = "取得元: Linux ホスト"
        DiskText = "40.0%"
        DiskLevel = 0
        MemoryText = "20.0%"
        MemoryLevel = 0
        HeadroomText = "あと約 12 台"
        HeadroomDisclaimer = "目安です"
        SpeechSummary = "コンテナ環境は概ね安定しています。"
        Advices = [ { Severity = "ok"; Title = "問題なし"; Summary = "OK"; Detail = ""; ConfigSnippet = "" } ]
        SpaceConsumers = [ { Category = "イメージ"; Name = "Images"; SizeText = "3 GB"; ReclaimableText = "1.5 GB"; DetailText = "4 items" } ]
    }
    srv.UpdateSnapshot({ MobileDashboardSnapshot.Empty with Assistant = Some mockMobileAssistant })
    let pageReq = Encoding.ASCII.GetBytes(sprintf "GET /?t=%s HTTP/1.1\r\nHost: localhost\r\n\r\n" st.QrToken)
    let pageResp = Encoding.UTF8.GetString(srv.ProcessHttpBytes(pageReq))
    let snapReq = Encoding.ASCII.GetBytes(sprintf "GET /api/snapshot?t=%s HTTP/1.1\r\nHost: localhost\r\n\r\n" st.QrToken)
    let snapResp = Encoding.UTF8.GetString(srv.ProcessHttpBytes(snapReq))
    let bodySplitIdx = snapResp.IndexOf("\r\n\r\n", StringComparison.Ordinal)
    let snapJsonBody = if bodySplitIdx >= 0 then snapResp.Substring(bodySplitIdx + 4) else ""
    use snapDoc = JsonDocument.Parse(snapJsonBody)
    let headroomJson = snapDoc.RootElement.GetProperty("assistant").GetProperty("headroomText").GetString()
    check "MobileSessionServer renders Assistant tab, Web Speech TTS, and snapshot JSON" (
        pageResp.Contains("tab-assistant")
        && pageResp.Contains("speechSynthesis")
        && snapResp.Contains("\"headroomText\"")
        && headroomJson = "あと約 12 台")

    // 12. MainViewModel end-to-end with mock hostResourceFetcher & speechSpeaker + current AppVersion
    let mutable spokenLog : (string * string * string) list = []
    use vm =
        new MainViewModel(
            startAutomatically = false,
            hostResourceFetcher = (fun () -> async.Return (Ok healthyHost)),
            containerListFetcher = (fun () -> async.Return (Ok [])),
            statsFetcher = (fun () -> async.Return (Ok statsSample)),
            connectionChecker = (fun () -> async.Return (Ok ())),
            speechSpeaker = (fun key lang text ->
                spokenLog <- (key, lang, text) :: spokenLog
                Ok true)
        )
    vm.RefreshAsync() |> Async.RunSynchronously
    vm.ToggleSpeakAssistant()
    check (sprintf "MainViewModel evaluates Assistant, toggles TTS, and reports v%s" AppVersion.FallbackVersion) (
        vm.HasAssistantReport
        && vm.AssistantHeadroomValueText.Contains("12")
        && vm.IsSpeaking
        && vm.ActiveSpeechKey = "assistant:summary"
        && spokenLog.Length = 1
        && vm.CurrentAppVersionText.Contains(AppVersion.FallbackVersion))

    // 13. Localized Assistant evaluation & SpeechSummary across zh-CN / ko-KR / fr-FR
    let pressureHost =
        { healthyHost with
            Disk = Some { MountPoint = "/"; TotalBytes = 100_000_000_000L; UsedBytes = 95_000_000_000L; AvailableBytes = 5_000_000_000L; UsedPercent = 95.0; IsHostReferenceOnly = false }
            Memory = Some { TotalBytes = 16_000_000_000L; UsedBytes = 14_400_000_000L; AvailableBytes = 1_600_000_000L; UsedPercent = 90.0; IsEngineVmEstimate = false } }
    let zhReport = AssistantAdvisor.evaluate "zh-CN" pressureHost statsSample [] []
    let koReport = AssistantAdvisor.evaluate "ko-KR" pressureHost statsSample [] []
    let frReport = AssistantAdvisor.evaluate "fr-FR" pressureHost statsSample [] []
    check "Assistant speech & advices localize cleanly without English fallback in zh-CN / ko-KR / fr-FR" (
        zhReport.SpeechSummary.Contains("磁盘使用率")
        && not (zhReport.SpeechSummary.Contains("Disk usage"))
        && zhReport.SpeechSummary.Contains("。")
        && koReport.SpeechSummary.Contains("디스크 사용률")
        && not (koReport.SpeechSummary.Contains("Disk usage"))
        && not (koReport.SpeechSummary.Contains("Resource usage"))
        && frReport.SpeechSummary.Contains("L’utilisation du disque")
        && not (frReport.SpeechSummary.Contains("Disk usage"))
        && not (frReport.SpeechSummary.Contains("。"))
        && frReport.Advices |> List.forall (fun a -> not (a.Detail.StartsWith("Consider "))))

    // 14. ToggleSpeakAssistant vs ToggleSpeakFaq language propagation under ko-KR UI
    vm.ToggleSpeakAssistant() // stop current
    vm.Language <- (vm.Languages |> Array.find (fun o -> o.Key = "ko-KR"))
    vm.ToggleSpeakAssistant()
    let _, assistantSpeakLang, assistantSpeakText = spokenLog.Head
    vm.ToggleSpeakAssistant() // stop
    let faqItem = vm.FilteredFaqItems.[0]
    vm.ToggleSpeakFaq(faqItem)
    let _, faqSpeakLang, _ = spokenLog.Head
    check "ToggleSpeakAssistant uses UI language (ko-KR) while ToggleSpeakFaq uses resolved FAQ language (en-US)" (
        assistantSpeakLang = "ko-KR"
        && assistantSpeakText.Contains("컨테이너 환경")
        && faqSpeakLang = "en-US")

    printfn "\nALL %d CHECKS PASSED!" checks
finally
    ComposeRepository.CustomDatabasePath <- None
    AppSettings.CustomFilePath <- None
    try if File.Exists(testDbPath) then File.Delete(testDbPath) with _ -> ()
    try if File.Exists(testSettingsPath) then File.Delete(testSettingsPath) with _ -> ()
