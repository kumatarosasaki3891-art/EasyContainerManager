namespace EasyContainerManager.Models

open System
open System.Globalization
open System.Text.Json
open System.Text.RegularExpressions
open Avalonia.Media
open EasyContainerManager

/// <summary>ホストおよびコンテナエンジンのリソース取得元区分。</summary>
type ResourceSourceKind =
    | LinuxHost
    | RemoteSshHost
    | WindowsHostAndVm
    | EngineOnly

/// <summary>ディスク容量スナップショット。</summary>
type DiskUsageSnapshot = {
    MountPoint: string
    TotalBytes: int64
    UsedBytes: int64
    AvailableBytes: int64
    UsedPercent: float
    IsHostReferenceOnly: bool
}

/// <summary>メモリ使用量スナップショット。</summary>
type MemoryUsageSnapshot = {
    TotalBytes: int64
    UsedBytes: int64
    AvailableBytes: int64
    UsedPercent: float
    IsEngineVmEstimate: bool
}

/// <summary>system df カテゴリ別の容量集計。</summary>
type SystemDfCategory = {
    CategoryType: string
    TotalCount: int
    ActiveCount: int
    SizeBytes: int64
    ReclaimableBytes: int64
    ReclaimableText: string
}

/// <summary>コンテナごとのログ設定と判明したファイルサイズ。</summary>
type ContainerLogStat = {
    ContainerId: string
    ContainerName: string
    LogDriver: string
    LogPath: string
    LogMaxSize: string
    LogMaxFile: string
    LogSizeBytes: int64 option
}

/// <summary>engine info JSON から抽出したホスト・VM 情報。</summary>
type EngineHostInfo = {
    MemTotalBytes: int64 option
    CpuCount: int option
    OperatingSystem: string
    DockerRootDir: string
    LoggingDriver: string
}

/// <summary>アシスタント診断への入力となるホスト・エンジンリソーススナップショット。</summary>
type HostResourceSnapshot = {
    CollectedAtUtc: string
    SourceKind: ResourceSourceKind
    EngineOs: string
    DockerRootDir: string
    EngineCpuCount: int option
    EngineMemTotalBytes: int64 option
    Disk: DiskUsageSnapshot option
    Memory: MemoryUsageSnapshot option
    SystemDf: SystemDfCategory list
    ContainerLogs: ContainerLogStat list
}

/// <summary>アシスタント所見の重大度。</summary>
[<RequireQualifiedAccess>]
type AssistantSeverity =
    | Ok
    | Info
    | Warning
    | Danger

/// <summary>平均使用量に基づくコンテナ増設余裕の概算結果。</summary>
type CapacityHeadroomEstimate = {
    EstimatedAdditionalContainers: int
    RunningSampleCount: int
    AverageContainerMemoryBytes: int64
    SafeAvailableMemoryBytes: int64
}

/// <summary>容量を消費している要素の明細。</summary>
type SpaceConsumerItem = {
    CategoryKey: string
    Name: string
    SizeBytes: int64
    ReclaimableBytes: int64 option
    DetailText: string
}

/// <summary>ルールベースアシスタントが生成する 1 件分のアドバイスカード。</summary>
type AssistantAdviceItem = {
    Id: string
    Severity: AssistantSeverity
    CategoryKey: string
    TitleKey: string
    Summary: string
    Detail: string
    SnippetTitle: string option
    ConfigSnippet: string option
}

/// <summary>ルールベースアシスタントの評価レポート全体。</summary>
type AssistantReport = {
    EvaluatedAtUtc: string
    SourceKind: ResourceSourceKind
    OverallSeverity: AssistantSeverity
    DiskLevel: int
    MemoryLevel: int
    LogLevel: int
    Disk: DiskUsageSnapshot option
    Memory: MemoryUsageSnapshot option
    Headroom: CapacityHeadroomEstimate option
    SpaceConsumers: SpaceConsumerItem list
    Advices: AssistantAdviceItem list
    SpeechSummary: string
}

/// <summary>ホスト／エンジンリソースの純粋パーサーとルールベース診断エンジンを提供するモジュール。</summary>
module AssistantAdvisor =

    /// <summary>ディスク使用率の警告しきい値（85%）。</summary>
    let diskWarningPercent = 85.0

    /// <summary>ディスク使用率の危険しきい値（95%）。</summary>
    let diskDangerPercent = 95.0

    /// <summary>メモリ使用率の警告しきい値（80%）。</summary>
    let memoryWarningPercent = 80.0

    /// <summary>メモリ使用率の危険しきい値（90%）。</summary>
    let memoryDangerPercent = 90.0

    /// <summary>単一コンテナログ肥大化の警告しきい値（100 MiB）。</summary>
    let logWarningBytes = 100L * 1024L * 1024L

    /// <summary>単一コンテナログ肥大化の危険しきい値（500 MiB）。</summary>
    let logDangerBytes = 500L * 1024L * 1024L

    /// <summary>増設余力算出時に確保する安全メモリ余裕割合（20%）。</summary>
    let memoryReserveRatio = 0.20

    /// <summary>Docker daemon.json 用ローテーション設定例。</summary>
    let daemonJsonRotationSnippet =
        """{
  "log-driver": "json-file",
  "log-opts": {
    "max-size": "10m",
    "max-file": "3"
  }
}"""

    /// <summary>Compose (compose.yaml) 用ローテーション設定例。</summary>
    let composeRotationSnippet =
        """logging:
  driver: "json-file"
  options:
    max-size: "10m"
    max-file: "3" """.TrimEnd()

    /// <summary>コピー提示用の標準ローテーション設定例（daemon.json / compose.yaml）。</summary>
    let combinedRotationSnippet =
        "# /etc/docker/daemon.json\n"
        + daemonJsonRotationSnippet
        + "\n\n# compose.yaml (service level)\n"
        + composeRotationSnippet

    let private trimOrEmpty (s: string) =
        if isNull s then "" else s.Trim()

    let private parseInt64Safe (s: string) : int64 option =
        match Int64.TryParse(trimOrEmpty s, NumberStyles.Integer, CultureInfo.InvariantCulture) with
        | true, v when v >= 0L -> Some v
        | _ -> None

    let private parseIntSafe (s: string) : int option =
        match Int32.TryParse(trimOrEmpty s, NumberStyles.Integer, CultureInfo.InvariantCulture) with
        | true, v when v >= 0 -> Some v
        | _ -> None

    let private tryPropAny (names: string list) (element: JsonElement) : JsonElement option =
        if element.ValueKind <> JsonValueKind.Object then None
        else
            element.EnumerateObject()
            |> Seq.tryFind (fun prop -> names |> List.exists (fun n -> String.Equals(prop.Name, n, StringComparison.OrdinalIgnoreCase)))
            |> Option.map (fun prop -> prop.Value)

    let private strPropAny (names: string list) (element: JsonElement) : string =
        match tryPropAny names element with
        | Some v when v.ValueKind = JsonValueKind.String -> v.GetString() |> trimOrEmpty
        | Some v when v.ValueKind <> JsonValueKind.Null && v.ValueKind <> JsonValueKind.Undefined -> v.ToString().Trim()
        | _ -> ""

    let private int64PropOpt (names: string list) (element: JsonElement) : int64 option =
        match tryPropAny names element with
        | Some v when v.ValueKind = JsonValueKind.Number ->
            match v.TryGetInt64() with
            | true, n when n >= 0L -> Some n
            | _ -> None
        | Some v when v.ValueKind = JsonValueKind.String -> parseInt64Safe (v.GetString())
        | _ -> None

    let private intPropOpt (names: string list) (element: JsonElement) : int option =
        match tryPropAny names element with
        | Some v when v.ValueKind = JsonValueKind.Number ->
            match v.TryGetInt32() with
            | true, n when n >= 0 -> Some n
            | _ -> None
        | Some v when v.ValueKind = JsonValueKind.String -> parseIntSafe (v.GetString())
        | _ -> None

    let private parseObjects (output: string) : JsonElement list =
        let text = trimOrEmpty output
        if String.IsNullOrWhiteSpace(text) then []
        elif text.StartsWith("[", StringComparison.Ordinal) then
            use doc = JsonDocument.Parse(text)
            doc.RootElement.EnumerateArray() |> Seq.map (fun item -> item.Clone()) |> Seq.toList
        else
            text.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
            |> Array.choose (fun line ->
                let t = line.Trim()
                if String.IsNullOrWhiteSpace(t) || not (t.StartsWith("{", StringComparison.Ordinal)) then None
                else
                    use doc = JsonDocument.Parse(t)
                    Some(doc.RootElement.Clone()))
            |> Array.toList

    /// <summary>POSIX `df -Pk` 出力（改行折り返し行を含む）を解析して DiskUsageSnapshot を返す。</summary>
    let parseDfPk (output: string) : DiskUsageSnapshot option =
        if String.IsNullOrWhiteSpace(output) then None
        else
            let lines =
                output.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
                |> Array.map (fun l -> l.Trim())
                |> Array.filter (fun l -> not (String.IsNullOrWhiteSpace(l)))

            let dataLines =
                lines
                |> Array.filter (fun l -> not (l.StartsWith("Filesystem", StringComparison.OrdinalIgnoreCase)))

            // 長いデバイス名による 2 行折り返しを結合
            let merged = ResizeArray<string>()
            let mutable i = 0
            while i < dataLines.Length do
                let cur = dataLines.[i]
                let parts = Regex.Split(cur, @"\s+")
                if parts.Length = 1 && i + 1 < dataLines.Length then
                    merged.Add(cur + " " + dataLines.[i + 1])
                    i <- i + 2
                else
                    merged.Add(cur)
                    i <- i + 1

            let parsed =
                merged
                |> Seq.choose (fun line ->
                    let m = Regex.Match(line, @"^\S+\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)%\s+(.+?)\s*$")
                    if not m.Success then None
                    else
                        match parseInt64Safe m.Groups.[1].Value,
                              parseInt64Safe m.Groups.[2].Value,
                              parseInt64Safe m.Groups.[3].Value with
                        | Some totalKb, Some usedKb, Some availKb when totalKb > 0L ->
                            let totalBytes = totalKb * 1024L
                            let usedBytes = usedKb * 1024L
                            let availBytes = availKb * 1024L
                            let pct = Math.Clamp(float usedBytes / float totalBytes * 100.0, 0.0, 100.0)
                            Some {
                                MountPoint = m.Groups.[5].Value.Trim()
                                TotalBytes = totalBytes
                                UsedBytes = usedBytes
                                AvailableBytes = availBytes
                                UsedPercent = pct
                                IsHostReferenceOnly = false
                            }
                        | _ -> None)
                |> Seq.toList

            parsed |> List.tryHead

    /// <summary>`LC_ALL=C free -b` 出力から Mem 行を解析して MemoryUsageSnapshot を返す。</summary>
    let parseFreeBytes (output: string) : MemoryUsageSnapshot option =
        if String.IsNullOrWhiteSpace(output) then None
        else
            let lines = output.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
            lines
            |> Array.tryPick (fun raw ->
                let trimmed = raw.Trim()
                if trimmed.StartsWith("Mem:", StringComparison.OrdinalIgnoreCase) then
                    let cols = Regex.Split(trimmed, @"\s+")
                    if cols.Length >= 4 then
                        match parseInt64Safe cols.[1], parseInt64Safe cols.[2], parseInt64Safe cols.[3] with
                        | Some total, Some rawUsed, Some freeBytes when total > 0L ->
                            let availOpt = if cols.Length >= 7 then parseInt64Safe cols.[6] else None
                            let buffCache = if cols.Length >= 6 then parseInt64Safe cols.[5] |> Option.defaultValue 0L else 0L
                            let avail =
                                match availOpt with
                                | Some a -> min total a
                                | None -> min total (freeBytes + buffCache)
                            let effectiveUsed = max 0L (total - avail)
                            let usedForPct = if availOpt.IsSome || buffCache > 0L then effectiveUsed else min total rawUsed
                            let pct = Math.Clamp(float usedForPct / float total * 100.0, 0.0, 100.0)
                            Some {
                                TotalBytes = total
                                UsedBytes = usedForPct
                                AvailableBytes = total - usedForPct
                                UsedPercent = pct
                                IsEngineVmEstimate = false
                            }
                        | _ -> None
                    else None
                else None)

    /// <summary>`/proc/meminfo` の出力から MemoryUsageSnapshot を解析する。</summary>
    let parseProcMemInfo (output: string) : MemoryUsageSnapshot option =
        if String.IsNullOrWhiteSpace(output) then None
        else
            let map =
                output.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
                |> Array.choose (fun line ->
                    let m = Regex.Match(line, @"^([A-Za-z0-9_]+):\s*(\d+)\s*kB", RegexOptions.IgnoreCase)
                    if m.Success then
                        parseInt64Safe m.Groups.[2].Value
                        |> Option.map (fun kb -> m.Groups.[1].Value, kb * 1024L)
                    else None)
                |> Map.ofArray

            match Map.tryFind "MemTotal" map with
            | Some total when total > 0L ->
                let availOpt = Map.tryFind "MemAvailable" map
                let avail =
                    match availOpt with
                    | Some a -> min total a
                    | None ->
                        let freeB = Map.tryFind "MemFree" map |> Option.defaultValue 0L
                        let buffers = Map.tryFind "Buffers" map |> Option.defaultValue 0L
                        let cached = Map.tryFind "Cached" map |> Option.defaultValue 0L
                        min total (freeB + buffers + cached)
                let used = max 0L (total - avail)
                let pct = Math.Clamp(float used / float total * 100.0, 0.0, 100.0)
                Some {
                    TotalBytes = total
                    UsedBytes = used
                    AvailableBytes = avail
                    UsedPercent = pct
                    IsEngineVmEstimate = false
                }
            | _ -> None

    let private stripParenthesizedPercent (raw: string) : string =
        let idx = raw.IndexOf('(')
        if idx >= 0 then raw.Substring(0, idx).Trim() else trimOrEmpty raw

    /// <summary>`system df --format json / {{json .}}` の出力からカテゴリ別の容量集計を解析する。</summary>
    let parseSystemDfSummaryJson (output: string) : SystemDfCategory list =
        try
            parseObjects output
            |> List.choose (fun elem ->
                let catType = strPropAny [ "Type" ] elem
                if String.IsNullOrWhiteSpace(catType) then None
                else
                    let totalCount = intPropOpt [ "TotalCount" ] elem |> Option.defaultValue 0
                    let activeCount = intPropOpt [ "Active" ] elem |> Option.defaultValue 0
                    let sizeRaw = strPropAny [ "Size" ] elem
                    let sizeBytes =
                        match int64PropOpt [ "Size" ] elem with
                        | Some b -> b
                        | None -> VolumeParser.parseByteSize (stripParenthesizedPercent sizeRaw) |> Option.defaultValue 0L
                    let recRaw = strPropAny [ "Reclaimable" ] elem
                    let recBytes =
                        match int64PropOpt [ "Reclaimable" ] elem with
                        | Some b -> b
                        | None -> VolumeParser.parseByteSize (stripParenthesizedPercent recRaw) |> Option.defaultValue 0L
                    Some {
                        CategoryType = catType
                        TotalCount = totalCount
                        ActiveCount = activeCount
                        SizeBytes = sizeBytes
                        ReclaimableBytes = recBytes
                        ReclaimableText = if String.IsNullOrWhiteSpace(recRaw) then VolumeParser.formatByteSize recBytes else recRaw
                    })
        with _ -> []

    /// <summary>テキスト形式の `system df` 出力を解析する。</summary>
    let parseSystemDfSummaryText (output: string) : SystemDfCategory list =
        if String.IsNullOrWhiteSpace(output) then []
        else
            output.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
            |> Array.choose (fun raw ->
                let trimmed = raw.Trim()
                if trimmed.StartsWith("TYPE", StringComparison.OrdinalIgnoreCase) then None
                else
                    let m = Regex.Match(trimmed, @"^(Images|Containers|Local Volumes|Build Cache)\s+(\d+)\s+(\d+)\s+(\S+)\s+(.+?)\s*$", RegexOptions.IgnoreCase)
                    if not m.Success then None
                    else
                        let catType = m.Groups.[1].Value.Trim()
                        let totalCnt = parseIntSafe m.Groups.[2].Value |> Option.defaultValue 0
                        let activeCnt = parseIntSafe m.Groups.[3].Value |> Option.defaultValue 0
                        let sizeRaw = m.Groups.[4].Value.Trim()
                        let recRaw = m.Groups.[5].Value.Trim()
                        let sizeBytes = VolumeParser.parseByteSize sizeRaw |> Option.defaultValue 0L
                        let recBytes = VolumeParser.parseByteSize (stripParenthesizedPercent recRaw) |> Option.defaultValue 0L
                        Some {
                            CategoryType = catType
                            TotalCount = totalCnt
                            ActiveCount = activeCnt
                            SizeBytes = sizeBytes
                            ReclaimableBytes = recBytes
                            ReclaimableText = recRaw
                        })
            |> Array.toList

    /// <summary>`info --format json / {{json .}}` の出力（Docker / Podman 両形式）を解析する。</summary>
    let parseEngineInfoJson (output: string) : EngineHostInfo =
        let empty = {
            MemTotalBytes = None
            CpuCount = None
            OperatingSystem = ""
            DockerRootDir = ""
            LoggingDriver = ""
        }
        try
            match parseObjects output |> List.tryHead with
            | None -> empty
            | Some root ->
                let hostElem = tryPropAny [ "host" ] root
                let storeElem = tryPropAny [ "store" ] root
                let memTotal =
                    int64PropOpt [ "MemTotal" ] root
                    |> Option.orElseWith (fun () -> hostElem |> Option.bind (int64PropOpt [ "memTotal" ]))
                let cpus =
                    intPropOpt [ "NCPU" ] root
                    |> Option.orElseWith (fun () -> hostElem |> Option.bind (intPropOpt [ "cpus" ]))
                let osName =
                    let direct = strPropAny [ "OperatingSystem" ] root
                    if not (String.IsNullOrWhiteSpace(direct)) then direct
                    else
                        let dist = hostElem |> Option.map (strPropAny [ "distribution"; "os" ]) |> Option.defaultValue ""
                        dist
                let rootDir =
                    let direct = strPropAny [ "DockerRootDir" ] root
                    if not (String.IsNullOrWhiteSpace(direct)) then direct
                    else storeElem |> Option.map (strPropAny [ "graphRoot" ]) |> Option.defaultValue ""
                let logDriver = strPropAny [ "LoggingDriver" ] root
                {
                    MemTotalBytes = memTotal
                    CpuCount = cpus
                    OperatingSystem = osName
                    DockerRootDir = rootDir
                    LoggingDriver = logDriver
                }
        with _ -> empty

    /// <summary>`stat -c '%s\t%n'` 出力（`<bytes>\t<path>` または `<bytes> <path>`）をマップへ解析する。</summary>
    let parseStatSizes (output: string) : Map<string, int64> =
        if String.IsNullOrWhiteSpace(output) then Map.empty
        else
            output.Split([| '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
            |> Array.choose (fun line ->
                let m = Regex.Match(line.Trim(), @"^(\d+)\s+(.+)$")
                if not m.Success then None
                else
                    match parseInt64Safe m.Groups.[1].Value with
                    | Some bytes -> Some(m.Groups.[2].Value.Trim(), bytes)
                    | None -> None)
            |> Map.ofArray

    /// <summary>エンジン総メモリと稼働中コンテナの統計（stats）から Windows VM 等のメモリ使用状況を試算する。</summary>
    let estimateWindowsVmMemory (engineMemTotalOpt: int64 option) (stats: ContainerStats list) : MemoryUsageSnapshot option =
        match engineMemTotalOpt with
        | Some total when total > 0L ->
            let usedSum =
                stats
                |> List.choose (fun s -> VolumeParser.parseByteSize s.MemoryUsed)
                |> List.sum
            let clampedUsed = min total (max 0L usedSum)
            let avail = max 0L (total - clampedUsed)
            let pct = Math.Clamp(float clampedUsed / float total * 100.0, 0.0, 100.0)
            Some {
                TotalBytes = total
                UsedBytes = clampedUsed
                AvailableBytes = avail
                UsedPercent = pct
                IsEngineVmEstimate = true
            }
        | _ -> None

    /// <summary>稼働中の統計一覧から 1 コンテナあたりの平均メモリ使用量（バイト）を算出する。</summary>
    let computeAverageContainerMemory (stats: ContainerStats list) : int * int64 =
        let samples =
            stats
            |> List.choose (fun s -> VolumeParser.parseByteSize s.MemoryUsed)
            |> List.filter (fun b -> b > 0L)
        if List.isEmpty samples then (0, 0L)
        else (samples.Length, List.sum samples / int64 samples.Length)

    let private categoryDisplayName (languageCode: string) (categoryKey: string) : string =
        match categoryKey with
        | "Images" -> Localization.translate languageCode "イメージ" "Images"
        | "Containers" -> Localization.translate languageCode "コンテナ" "Containers"
        | "Local Volumes" | "Volume" -> Localization.translate languageCode "ボリューム" "Volumes"
        | "Build Cache" -> Localization.translate languageCode "ビルドキャッシュ" "Build Cache"
        | "Image" -> Localization.translate languageCode "イメージ" "Images"
        | _ -> categoryKey

    /// <summary>ホスト・エンジン・コンテナ統計・ボリューム・イメージ情報からルールベース診断レポートを評価する。</summary>
    let evaluate
        (languageCode: string)
        (host: HostResourceSnapshot)
        (stats: ContainerStats list)
        (volumes: VolumeSnapshot list)
        (images: ImageInfo list)
        : AssistantReport =

        let loc ja en = Localization.translate languageCode ja en
        let fmt ja en (args: obj array) = String.Format(loc ja en, args)

        let effectiveMemory =
            match host.Memory with
            | Some m -> Some m
            | None -> estimateWindowsVmMemory host.EngineMemTotalBytes stats

        let diskLevel =
            match host.Disk with
            | Some d when d.UsedPercent >= diskDangerPercent -> 2
            | Some d when d.UsedPercent >= diskWarningPercent -> 1
            | Some _ -> 0
            | None -> -1

        let memoryLevel =
            match effectiveMemory with
            | Some m when m.UsedPercent >= memoryDangerPercent -> 2
            | Some m when m.UsedPercent >= memoryWarningPercent -> 1
            | Some _ -> 0
            | None -> -1

        let sizedLogs =
            host.ContainerLogs
            |> List.choose (fun l -> l.LogSizeBytes |> Option.map (fun b -> l, b))
            |> List.sortByDescending snd

        let maxLogBytes =
            sizedLogs |> List.tryHead |> Option.map snd |> Option.defaultValue 0L

        let logLevel =
            if maxLogBytes >= logDangerBytes then 2
            elif maxLogBytes >= logWarningBytes then 1
            else 0

        let advices = ResizeArray<AssistantAdviceItem>()

        // 1. ディスク容量圧迫チェック
        match host.Disk with
        | Some d when diskLevel >= 1 ->
            let sev = if diskLevel >= 2 then AssistantSeverity.Danger else AssistantSeverity.Warning
            let titleKey =
                if diskLevel >= 2 then "ディスク容量が危険水準です"
                else "ディスク容量が逼迫しています"
            let summary =
                fmt "{0} の使用率が {1:0.#}%（空き {2} / 全体 {3}）に達しています。"
                    "{0} usage is at {1:0.#}% ({2} free of {3})."
                    [| box d.MountPoint; box d.UsedPercent; box (VolumeParser.formatByteSize d.AvailableBytes); box (VolumeParser.formatByteSize d.TotalBytes) |]
            let detail =
                if d.IsHostReferenceOnly then
                    loc "不要なイメージ・ビルドキャッシュ・未使用ボリュームの整理、またはストレージの増設をご検討ください。（※Windows のドライブ参考値です）"
                        "Consider cleaning up unused images/build cache/volumes or expanding storage. (Note: Windows host drive reference)"
                else
                    loc "不要なイメージ・ビルドキャッシュ・未使用ボリュームの整理、またはストレージの増設をご検討ください。"
                        "Consider cleaning up unused images, build cache, and unused volumes, or expanding storage."
            advices.Add({
                Id = "disk-pressure"
                Severity = sev
                CategoryKey = "disk"
                TitleKey = titleKey
                Summary = summary
                Detail = detail
                SnippetTitle = None
                ConfigSnippet = None
            })
        | _ -> ()

        // 2. メモリ逼迫チェック
        match effectiveMemory with
        | Some m when memoryLevel >= 1 ->
            let sev = if memoryLevel >= 2 then AssistantSeverity.Danger else AssistantSeverity.Warning
            let titleKey =
                if memoryLevel >= 2 then "メモリ使用率が危険水準です"
                else "メモリ使用率が高くなっています"
            let summary =
                fmt "メモリ使用率が {0:0.#}%（使用 {1} / 合計 {2}）です。"
                    "Memory usage is {0:0.#}% ({1} used of {2})."
                    [| box m.UsedPercent; box (VolumeParser.formatByteSize m.UsedBytes); box (VolumeParser.formatByteSize m.TotalBytes) |]
            let detail =
                if m.IsEngineVmEstimate then
                    loc "コンテナごとのメモリ上限設定の見直しや、Docker Desktop / VM への割り当てメモリ増設をご検討ください。"
                        "Consider reviewing container memory limits or increasing memory allocated to the Docker Desktop / engine VM."
                else
                    loc "メモリ消費の大きいコンテナの見直しや、物理メモリ・スワップの増設をご検討ください。"
                        "Consider reviewing memory-heavy containers or expanding host RAM."
            advices.Add({
                Id = "memory-pressure"
                Severity = sev
                CategoryKey = "memory"
                TitleKey = titleKey
                Summary = summary
                Detail = detail
                SnippetTitle = None
                ConfigSnippet = None
            })
        | _ -> ()

        // 3. 増設余裕の概算（余裕時のみ）
        let headroomOpt =
            match effectiveMemory with
            | Some m when memoryLevel = 0 && diskLevel <= 0 ->
                let sampleCount, avgBytes = computeAverageContainerMemory stats
                if sampleCount > 0 && avgBytes > 0L then
                    let reserveBytes = int64 (float m.TotalBytes * memoryReserveRatio)
                    let safeAvail = max 0L (m.AvailableBytes - reserveBytes)
                    let estCount = Math.Clamp(int (safeAvail / avgBytes), 0, 999)
                    Some {
                        EstimatedAdditionalContainers = estCount
                        RunningSampleCount = sampleCount
                        AverageContainerMemoryBytes = avgBytes
                        SafeAvailableMemoryBytes = safeAvail
                    }
                else None
            | _ -> None

        match headroomOpt with
        | Some h ->
            let summary =
                fmt "現在の空きメモリ（安全余裕 20% 除外後 {0}）から、同規模コンテナをあと約 {1} 台追加できる目安です。"
                    "With {0} safe available memory (after 20% reserve), roughly {1} more similar container(s) can be added."
                    [| box (VolumeParser.formatByteSize h.SafeAvailableMemoryBytes); box h.EstimatedAdditionalContainers |]
            let detail =
                fmt "平均使用メモリ {0} / 起動中 {1} 台から概算（目安であり保証値ではありません）"
                    "Estimated from avg {0} across {1} running container(s) (rough guide only)"
                    [| box (VolumeParser.formatByteSize h.AverageContainerMemoryBytes); box h.RunningSampleCount |]
            advices.Add({
                Id = "headroom-estimate"
                Severity = AssistantSeverity.Ok
                CategoryKey = "headroom"
                TitleKey = "コンテナ増設余裕の目安"
                Summary = summary
                Detail = detail
                SnippetTitle = None
                ConfigSnippet = None
            })
        | None -> ()

        // 4. 容量消費箇所の整理
        let consumers = ResizeArray<SpaceConsumerItem>()
        for df in host.SystemDf do
            if df.SizeBytes > 0L then
                let detail =
                    fmt "件数: {0}（稼働: {1}）" "Count: {0} (active: {1})" [| box df.TotalCount; box df.ActiveCount |]
                consumers.Add({
                    CategoryKey = df.CategoryType
                    Name = categoryDisplayName languageCode df.CategoryType
                    SizeBytes = df.SizeBytes
                    ReclaimableBytes = if df.ReclaimableBytes > 0L then Some df.ReclaimableBytes else None
                    DetailText = detail
                })

        let topVolumes =
            volumes
            |> List.choose (fun v -> v.SizeBytes |> Option.map (fun b -> v, b))
            |> List.filter (fun (_, b) -> b > 0L)
            |> List.sortByDescending snd
            |> List.truncate 3

        for (vol, bytes) in topVolumes do
            let statusTag = if vol.IsUnused then loc "未使用" "Unused" else loc "使用中" "In use"
            let attached =
                if List.isEmpty vol.AttachedContainers then statusTag
                else sprintf "%s · %s" statusTag (vol.AttachedContainers |> List.map (fun c -> c.ContainerName) |> String.concat ", ")
            consumers.Add({
                CategoryKey = "Volume"
                Name = VolumeParser.shortDisplayName vol.Name vol.IsAnonymous
                SizeBytes = bytes
                ReclaimableBytes = if vol.IsUnused then Some bytes else None
                DetailText = attached
            })

        let topImages =
            images
            |> List.choose (fun img -> VolumeParser.parseByteSize img.Size |> Option.map (fun b -> img, b))
            |> List.filter (fun (_, b) -> b > 0L)
            |> List.sortByDescending snd
            |> List.truncate 2

        for (img, bytes) in topImages do
            consumers.Add({
                CategoryKey = "Image"
                Name = img.Reference
                SizeBytes = bytes
                ReclaimableBytes = None
                DetailText = img.Created
            })

        let sortedConsumers =
            consumers
            |> Seq.sortByDescending (fun c -> c.SizeBytes)
            |> Seq.toList

        let totalReclaimableDf = host.SystemDf |> List.sumBy (fun d -> d.ReclaimableBytes)
        let unusedVolumes = volumes |> List.filter (fun v -> v.IsUnused)
        let unusedVolumeBytes = unusedVolumes |> List.choose (fun v -> v.SizeBytes) |> List.sum

        if totalReclaimableDf >= 1024L * 1024L * 1024L || unusedVolumeBytes >= 500L * 1024L * 1024L then
            let detailParts =
                [ if totalReclaimableDf > 0L then
                      yield fmt "再利用可能領域（system df）: {0}" "Reclaimable space (system df): {0}" [| box (VolumeParser.formatByteSize totalReclaimableDf) |]
                  if unusedVolumeBytes > 0L then
                      yield fmt "未使用ボリューム: {0}件 ({1})" "Unused volumes: {0} ({1})" [| box unusedVolumes.Length; box (VolumeParser.formatByteSize unusedVolumeBytes) |] ]
                |> String.concat " / "
            advices.Add({
                Id = "space-reclaimable"
                Severity = AssistantSeverity.Info
                CategoryKey = "storage"
                TitleKey = "整理可能なディスク容量があります"
                Summary = detailParts
                Detail = loc "読み取り専用のため自動削除は行いません。ボリュームやイメージタブで不要データを確認した上で整理をご検討ください。"
                             "Read-only mode never deletes data automatically. Review unused volumes and images before manually cleaning up."
                SnippetTitle = None
                ConfigSnippet = None
            })

        // 5. ログ肥大化・ローテーション未設定チェック
        let bloatedLogs = sizedLogs |> List.filter (fun (_, b) -> b >= logWarningBytes)
        let unrotatedJsonLogs =
            host.ContainerLogs
            |> List.filter (fun l ->
                l.LogDriver.Equals("json-file", StringComparison.OrdinalIgnoreCase)
                && String.IsNullOrWhiteSpace(l.LogMaxSize))

        if not (List.isEmpty bloatedLogs) then
            let sev = if logLevel >= 2 then AssistantSeverity.Danger else AssistantSeverity.Warning
            let topNames =
                bloatedLogs
                |> List.truncate 3
                |> List.map (fun (l, b) -> sprintf "%s (%s)" l.ContainerName (VolumeParser.formatByteSize b))
                |> String.concat ", "
            let hasMissingRotation = bloatedLogs |> List.exists (fun (l, _) -> String.IsNullOrWhiteSpace(l.LogMaxSize))
            let detail =
                if hasMissingRotation then
                    loc "ログローテーション（max-size / max-file）が未設定です。以下の設定例を daemon.json または compose.yaml に追加することを推奨します（本アプリが設定ファイルを自動編集することはありません）。"
                        "Log rotation (max-size / max-file) is not configured. Consider adding the snippet below to daemon.json or compose.yaml (never applied automatically)."
                else
                    loc "ローテーション設定は有効ですがログ容量が大きくなっています。ログ出力レベルや max-size / max-file の見直しをご検討ください。"
                        "Log rotation is configured, yet log size is large. Consider adjusting log verbosity or max-size / max-file."
            advices.Add({
                Id = "log-bloat"
                Severity = sev
                CategoryKey = "logs"
                TitleKey = "コンテナログの肥大化を検知"
                Summary = fmt "大きなログファイル: {0}" "Large container logs: {0}" [| box topNames |]
                Detail = detail
                SnippetTitle = Some (loc "ローテーション設定例（コピー用）" "Log rotation config example (copy)")
                ConfigSnippet = Some combinedRotationSnippet
            })
        elif not (List.isEmpty unrotatedJsonLogs) then
            let names =
                unrotatedJsonLogs
                |> List.truncate 4
                |> List.map (fun l -> l.ContainerName)
                |> String.concat ", "
            let suffix =
                if unrotatedJsonLogs.Length > 4 then sprintf " (+%d)" (unrotatedJsonLogs.Length - 4)
                else ""
            advices.Add({
                Id = "log-rotation-missing"
                Severity = AssistantSeverity.Info
                CategoryKey = "logs"
                TitleKey = "ログローテーション未設定のコンテナ"
                Summary = fmt "json-file で max-size 未設定: {0}{1}" "json-file without max-size: {0}{1}" [| box names; box suffix |]
                Detail = loc "長時間稼働するとログが際限なく増える可能性があります。daemon.json または compose.yaml で max-size / max-file を設定すると安全です（自動変更は行いません）。"
                             "Long-running containers without max-size may grow logs indefinitely. Configure max-size / max-file in daemon.json or compose.yaml (never modified automatically)."
                SnippetTitle = Some (loc "ローテーション設定例（コピー用）" "Log rotation config example (copy)")
                ConfigSnippet = Some combinedRotationSnippet
            })

        // 6. Windows + Docker Desktop / Podman VM 注記
        if host.SourceKind = WindowsHostAndVm then
            advices.Add({
                Id = "windows-vm-note"
                Severity = AssistantSeverity.Info
                CategoryKey = "environment"
                TitleKey = "Windows 環境の取得先に関する注記"
                Summary = loc "Windows ではコンテナ実体が VM 内で動作するため、ホスト側のドライブ容量とエンジンの総メモリ・system df を組み合わせて表示しています。"
                              "On Windows, containers run inside a VM; disk shows the host drive reference while memory uses the engine VM limit and container stats."
                Detail = loc "正確な Linux ホスト値が必要な場合は、SSH 接続先として Linux サーバーを登録して確認できます。"
                             "For direct Linux host df/free metrics, you can also connect to a Linux host via SSH."
                SnippetTitle = None
                ConfigSnippet = None
            })

        let adviceList = advices |> Seq.toList
        let hasWarningOrDanger =
            adviceList |> List.exists (fun a -> a.Severity = AssistantSeverity.Warning || a.Severity = AssistantSeverity.Danger)

        let finalAdvices =
            if not hasWarningOrDanger && not (adviceList |> List.exists (fun a -> a.Id = "headroom-estimate")) then
                {
                    Id = "all-healthy"
                    Severity = AssistantSeverity.Ok
                    CategoryKey = "status"
                    TitleKey = "主要なリソース異常はありません"
                    Summary = loc "ディスク・メモリ・コンテナログに緊急の逼迫は見られません。" "No critical pressure detected on disk, memory, or container logs."
                    Detail = loc "定期更新ごとに状態を再確認します。" "Resources are re-evaluated automatically on refresh."
                    SnippetTitle = None
                    ConfigSnippet = None
                } :: adviceList
            else
                adviceList

        let overallSeverity =
            if finalAdvices |> List.exists (fun a -> a.Severity = AssistantSeverity.Danger) then AssistantSeverity.Danger
            elif finalAdvices |> List.exists (fun a -> a.Severity = AssistantSeverity.Warning) then AssistantSeverity.Warning
            elif finalAdvices |> List.exists (fun a -> a.Severity = AssistantSeverity.Info) then AssistantSeverity.Info
            else AssistantSeverity.Ok

        // TTS 用読み上げサマリー（絵文字を排した自然な文）
        let speechParts = ResizeArray<string>()
        let overallSpeech =
            match overallSeverity with
            | AssistantSeverity.Danger -> loc "リソースが危険水準に達しています。" "Resource usage is at a critical level."
            | AssistantSeverity.Warning -> loc "リソースに注意が必要です。" "Resource usage needs attention."
            | AssistantSeverity.Info | AssistantSeverity.Ok -> loc "コンテナ環境は概ね安定しています。" "Your container environment looks healthy."
        speechParts.Add(overallSpeech)
        match host.Disk with
        | Some d ->
            speechParts.Add(
                fmt "ディスク使用率は {0:0.#} パーセント、空き容量は {1} です。"
                    "Disk usage is {0:0.#} percent with {1} available."
                    [| box d.UsedPercent; box (VolumeParser.formatByteSize d.AvailableBytes) |])
        | None -> ()
        match effectiveMemory with
        | Some m ->
            speechParts.Add(
                fmt "メモリ使用率は {0:0.#} パーセント、空きメモリは {1} です。"
                    "Memory usage is {0:0.#} percent with {1} available."
                    [| box m.UsedPercent; box (VolumeParser.formatByteSize m.AvailableBytes) |])
        | None -> ()
        match headroomOpt with
        | Some h ->
            speechParts.Add(
                fmt "現在の平均使用メモリから、あと約 {0} 台のコンテナを追加できる目安です。"
                    "Based on current container average memory, roughly {0} more containers can be added."
                    [| box h.EstimatedAdditionalContainers |])
        | None -> ()
        let speechSentenceSep =
            if languageCode.StartsWith("ja", StringComparison.OrdinalIgnoreCase)
               || languageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase) then
                "。"
            else
                ". "
        for adv in finalAdvices do
            if adv.Severity = AssistantSeverity.Danger || adv.Severity = AssistantSeverity.Warning then
                speechParts.Add(sprintf "%s%s%s" (Localization.translateKey languageCode adv.TitleKey) speechSentenceSep adv.Summary)

        {
            EvaluatedAtUtc = DateTimeOffset.UtcNow.ToString("o")
            SourceKind = host.SourceKind
            OverallSeverity = overallSeverity
            DiskLevel = diskLevel
            MemoryLevel = memoryLevel
            LogLevel = logLevel
            Disk = host.Disk
            Memory = effectiveMemory
            Headroom = headroomOpt
            SpaceConsumers = sortedConsumers
            Advices = finalAdvices
            SpeechSummary = String.concat " " speechParts
        }

/// <summary>UI 表示用のアシスタントアドバイス項目。</summary>
type AssistantAdviceDisplayItem(item: AssistantAdviceItem, languageCode: string) =
    member _.Item = item
    member _.SeverityBadge =
        match item.Severity with
        | AssistantSeverity.Danger -> "🔴"
        | AssistantSeverity.Warning -> "🟡"
        | AssistantSeverity.Info -> "ℹ️"
        | AssistantSeverity.Ok -> "🟢"
    member _.SeverityText =
        match item.Severity with
        | AssistantSeverity.Danger -> Localization.translate languageCode "危険" "Danger"
        | AssistantSeverity.Warning -> Localization.translate languageCode "注意" "Warning"
        | AssistantSeverity.Info -> Localization.translate languageCode "情報" "Info"
        | AssistantSeverity.Ok -> Localization.translate languageCode "問題なし" "OK"
    member _.SeverityBrush : IBrush =
        match item.Severity with
        | AssistantSeverity.Danger -> Brushes.Crimson
        | AssistantSeverity.Warning -> Brushes.DarkGoldenrod
        | AssistantSeverity.Info -> Brushes.SteelBlue
        | AssistantSeverity.Ok -> Brushes.SeaGreen
    member _.Title = Localization.translateKey languageCode item.TitleKey
    member _.Summary = item.Summary
    member _.Detail = item.Detail
    member _.HasDetail = not (String.IsNullOrWhiteSpace(item.Detail))
    member _.HasSnippet = item.ConfigSnippet |> Option.exists (String.IsNullOrWhiteSpace >> not)
    member _.SnippetTitle = item.SnippetTitle |> Option.defaultValue ""
    member _.ConfigSnippet = item.ConfigSnippet |> Option.defaultValue ""
    member _.CopySnippetLabel = Localization.translate languageCode "設定例をコピー" "Copy snippet"

/// <summary>UI 表示用の容量消費要素項目。</summary>
type SpaceConsumerDisplayItem(item: SpaceConsumerItem, languageCode: string) =
    member _.Item = item
    member _.CategoryLabel =
        match item.CategoryKey with
        | "Images" | "Image" -> Localization.translate languageCode "イメージ" "Images"
        | "Containers" -> Localization.translate languageCode "コンテナ" "Containers"
        | "Local Volumes" | "Volume" -> Localization.translate languageCode "ボリューム" "Volumes"
        | "Build Cache" -> Localization.translate languageCode "ビルドキャッシュ" "Build Cache"
        | other -> other
    member _.Name = item.Name
    member _.SizeText = VolumeParser.formatByteSize item.SizeBytes
    member _.HasReclaimable = item.ReclaimableBytes |> Option.exists (fun b -> b > 0L)
    member _.ReclaimableText =
        match item.ReclaimableBytes with
        | Some b when b > 0L ->
            String.Format(
                Localization.translate languageCode "再利用可能: {0}" "Reclaimable: {0}",
                VolumeParser.formatByteSize b)
        | _ -> ""
    member _.DetailText = item.DetailText
    member _.HasDetail = not (String.IsNullOrWhiteSpace(item.DetailText))
