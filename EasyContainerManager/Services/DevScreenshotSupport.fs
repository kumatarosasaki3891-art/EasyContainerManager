namespace EasyContainerManager.Services

open System
open System.IO
open EasyContainerManager.Models

/// <summary>開発・Store スクリーンショット撮影モードの設定および CLI 引数解析を行うモジュール。</summary>
module DevToolsConfig =
    let mutable IsScreenshotModeEnabled : bool =
#if DEBUG
        true
#else
        false
#endif
    let mutable AutoExportStoreScreenshots : bool = false
    let mutable AutoExportOutputDir : string option = None

    /// <summary>CLI 引数と環境変数から開発スクリーンショットモード設定を反映する。</summary>
    let parseCliArgs (argv: string[]) (getEnv: string -> string) : unit =
        let safeArgs = if isNull argv then [||] else argv
        let hasFlag =
            safeArgs
            |> Array.exists (fun a ->
                String.Equals(a, "--dev-screenshot", StringComparison.OrdinalIgnoreCase)
                || String.Equals(a, "--screenshot-mode", StringComparison.OrdinalIgnoreCase))
        let hasExportFlag =
            safeArgs
            |> Array.exists (fun a ->
                String.Equals(a, "--export-store-screenshots", StringComparison.OrdinalIgnoreCase))
        let envVal = try getEnv "ECM_DEV_SCREENSHOT" with _ -> ""
        let hasEnv = String.Equals(envVal, "1", StringComparison.Ordinal)

        let mutable outputDirOpt : string option = None
        for i in 0 .. safeArgs.Length - 2 do
            if String.Equals(safeArgs.[i], "--output-dir", StringComparison.OrdinalIgnoreCase)
               && not (String.IsNullOrWhiteSpace(safeArgs.[i + 1])) then
                outputDirOpt <- Some(safeArgs.[i + 1].Trim())

        if hasFlag || hasEnv || hasExportFlag then
            IsScreenshotModeEnabled <- true
        if hasExportFlag then
            AutoExportStoreScreenshots <- true
        if outputDirOpt.IsSome then
            AutoExportOutputDir <- outputDirOpt

    /// <summary>スクリーンショット保存先ディレクトリを解決する（未作成時は Pictures 配下）。</summary>
    let resolveScreenshotsDir (explicitDir: string option) : string =
        match explicitDir with
        | Some dir when not (String.IsNullOrWhiteSpace(dir)) -> dir.Trim()
        | _ ->
            let pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            let basePics =
                if not (String.IsNullOrWhiteSpace(pics)) then
                    pics
                else
                    let userProf = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    if not (String.IsNullOrWhiteSpace(userProf)) then
                        Path.Combine(userProf, "Pictures")
                    else
                        AppContext.BaseDirectory
            Path.Combine(basePics, "EasyContainerManager_Screenshots")

    /// <summary>言語コードをファイル名向けの短縮スラッグへ変換する。</summary>
    let shortLangSlug (languageCode: string) : string =
        let raw = if isNull languageCode then "" else languageCode.Trim()
        match raw with
        | "ja-JP" -> "ja"
        | "en-US" -> "en"
        | "zh-CN" -> "zh-CN"
        | "zh-TW" -> "zh-TW"
        | "ko-KR" -> "ko"
        | "fr-FR" -> "fr"
        | "de-DE" -> "de"
        | "es-ES" -> "es"
        | "it-IT" -> "it"
        | "pt-BR" -> "pt-BR"
        | "ru-RU" -> "ru"
        | "tw" | "tw-GH" -> "tw"
        | _ when String.IsNullOrWhiteSpace(raw) -> "en"
        | other -> other

    /// <summary>既存の store_*.png を走査し、上書きしない次の連番インデックス（1 始まり）を返す。</summary>
    let resolveNextBatchIndex (dir: string) (slugs: string seq) : int =
        let slugSet =
            System.Collections.Generic.HashSet<string>(
                slugs
                |> Seq.choose (fun s ->
                    if String.IsNullOrWhiteSpace(s) then None
                    else Some(s.Trim())),
                StringComparer.OrdinalIgnoreCase)
        if String.IsNullOrWhiteSpace(dir) || not (Directory.Exists(dir)) || slugSet.Count = 0 then
            1
        else
            let mutable maxIndex = 0
            for path in Directory.EnumerateFiles(dir, "store_*.png") do
                let stem = Path.GetFileNameWithoutExtension(path)
                if stem.StartsWith("store_", StringComparison.OrdinalIgnoreCase) then
                    let rest = stem.Substring(6)
                    if slugSet.Contains(rest) then
                        maxIndex <- max maxIndex 1
                    else
                        let sepIdx = rest.IndexOf('_')
                        if sepIdx > 0 then
                            let numPart = rest.Substring(0, sepIdx)
                            let slugPart = rest.Substring(sepIdx + 1)
                            if numPart |> Seq.forall Char.IsDigit then
                                match Int32.TryParse(numPart) with
                                | true, n when n > 0 && slugSet.Contains(slugPart) ->
                                    maxIndex <- max maxIndex n
                                | _ -> ()
            maxIndex + 1

    /// <summary>連番付きの Store スクリーンショットファイル名（store_01_ja.png 等）を生成する。</summary>
    let formatBatchFileName (batchIndex: int) (slug: string) : string =
        sprintf "store_%02d_%s.png" (max 1 batchIndex) slug

    /// <summary>既存ファイルと重複しない保存パス（重複時は _02, _03... 付与）を返す。</summary>
    let ensureUniqueFilePath (filePath: string) : string =
        if not (File.Exists(filePath)) then
            filePath
        else
            let dir = Path.GetDirectoryName(filePath) |> Option.ofObj |> Option.defaultValue ""
            let stem = Path.GetFileNameWithoutExtension(filePath)
            let ext = Path.GetExtension(filePath)
            let rec findNext n =
                let candidate = Path.Combine(dir, sprintf "%s_%02d%s" stem n ext)
                if File.Exists(candidate) then findNext (n + 1) else candidate
            findNext 2

/// <summary>Store スクリーンショット撮影用のインメモリ・サンプルデータ一式。</summary>
type DevSampleBundle = {
    Containers: ContainerInfo list
    Images: ImageInfo list
    Volumes: VolumeSnapshot list
    Stats: ContainerStats list
    HostResources: HostResourceSnapshot
    SampleLogText: string
}

/// <summary>実機エンジンに触れず各画面を綺麗に撮影するためのデモデータを生成するモジュール。</summary>
module DevSampleDataProvider =

    let createSamples () : DevSampleBundle =
        let gib = 1024L * 1024L * 1024L
        let mib = 1024L * 1024L

        let c1 =
            ContainerInfo(
                "9f8e7d6c5b4a",
                "web-nginx",
                "Up 3 days",
                "nginx:1.27-alpine",
                "3 days ago",
                initialPorts = [ ContainerPortBinding("0.0.0.0", "8080", "80/tcp") ],
                initialMounts = [ { MountType = "volume"; VolumeName = "web_static_assets"; Source = "/var/lib/docker/volumes/web_static_assets/_data"; Destination = "/usr/share/nginx/html"; ReadWrite = true } ],
                initialRestartCount = 0,
                initialOomKilled = false,
                initialExitCode = 0,
                initialInspectStatus = "running",
                initialLogPath = "/var/lib/docker/containers/9f8e7d6c5b4a/9f8e7d6c5b4a-json.log",
                initialLogDriver = "json-file",
                initialLogMaxSize = "10m",
                initialLogMaxFile = "3")

        let c2 =
            ContainerInfo(
                "1a2b3c4d5e6f",
                "app-api",
                "Up 3 days",
                "node:22-alpine",
                "3 days ago",
                initialPorts = [ ContainerPortBinding("127.0.0.1", "3000", "3000/tcp") ],
                initialMounts = [],
                initialRestartCount = 0,
                initialOomKilled = false,
                initialExitCode = 0,
                initialInspectStatus = "running",
                initialLogPath = "/var/lib/docker/containers/1a2b3c4d5e6f/1a2b3c4d5e6f-json.log",
                initialLogDriver = "json-file",
                initialLogMaxSize = "",
                initialLogMaxFile = "")

        let c3 =
            ContainerInfo(
                "7c6b5a4f3e2d",
                "postgres-db",
                "Up 3 days",
                "postgres:16-alpine",
                "3 days ago",
                initialPorts = [ ContainerPortBinding("127.0.0.1", "5432", "5432/tcp") ],
                initialMounts = [ { MountType = "volume"; VolumeName = "pg_main_data"; Source = "/var/lib/docker/volumes/pg_main_data/_data"; Destination = "/var/lib/postgresql/data"; ReadWrite = true } ],
                initialRestartCount = 0,
                initialOomKilled = false,
                initialExitCode = 0,
                initialInspectStatus = "running",
                initialLogPath = "/var/lib/docker/containers/7c6b5a4f3e2d/7c6b5a4f3e2d-json.log",
                initialLogDriver = "json-file",
                initialLogMaxSize = "10m",
                initialLogMaxFile = "3")

        let c4 =
            ContainerInfo(
                "2b3c4d5e6f7a",
                "redis-cache",
                "Up 2 days",
                "redis:7.4-alpine",
                "2 days ago",
                initialPorts = [ ContainerPortBinding("127.0.0.1", "6379", "6379/tcp") ],
                initialMounts = [],
                initialRestartCount = 0,
                initialOomKilled = false,
                initialExitCode = 0,
                initialInspectStatus = "running",
                initialLogPath = "/var/lib/docker/containers/2b3c4d5e6f7a/2b3c4d5e6f7a-json.log",
                initialLogDriver = "json-file",
                initialLogMaxSize = "10m",
                initialLogMaxFile = "3")

        let c5 =
            ContainerInfo(
                "4d5e6f7a8b9c",
                "batch-worker",
                "Exited (0) 2 hours ago",
                "python:3.12-slim",
                "5 days ago",
                initialPorts = [],
                initialMounts = [],
                initialRestartCount = 0,
                initialOomKilled = false,
                initialExitCode = 0,
                initialInspectStatus = "exited",
                initialLogPath = "/var/lib/docker/containers/4d5e6f7a8b9c/4d5e6f7a8b9c-json.log",
                initialLogDriver = "json-file",
                initialLogMaxSize = "10m",
                initialLogMaxFile = "3")

        let stats = [
            ContainerStats("web-nginx", "1.40%", "48MiB / 2GiB", "18.2MB / 42.1MB", memoryPercent = "2.34%")
            ContainerStats("app-api", "4.85%", "320MiB / 2GiB", "9.5MB / 14.8MB", memoryPercent = "15.63%")
            ContainerStats("postgres-db", "2.10%", "480MiB / 2GiB", "6.1MB / 8.4MB", memoryPercent = "23.44%")
            ContainerStats("redis-cache", "0.60%", "64MiB / 2GiB", "3.2MB / 4.1MB", memoryPercent = "3.13%")
        ]

        let images = [
            ImageInfo("sha256:aaa111", "nginx", "1.27-alpine", "43.5 MB", "2 weeks ago")
            ImageInfo("sha256:bbb222", "node", "22-alpine", "148 MB", "3 weeks ago")
            ImageInfo("sha256:ccc333", "postgres", "16-alpine", "265 MB", "3 weeks ago")
            ImageInfo("sha256:ddd444", "redis", "7.4-alpine", "41.2 MB", "1 month ago")
            ImageInfo("sha256:eee555", "python", "3.12-slim", "130 MB", "1 month ago")
        ]

        let anonHash = String.replicate 64 "a"
        let volumes : VolumeSnapshot list = [
            {
                Name = "pg_main_data"
                Driver = "local"
                Mountpoint = "/var/lib/docker/volumes/pg_main_data/_data"
                CreatedAt = "2026-11-26T10:15:00Z"
                SizeBytes = Some (2L * gib + 400L * mib)
                SizeText = "2.4 GB"
                Links = Some 1
                IsAnonymous = false
                IsUnused = false
                AttachedContainers = [ { ContainerId = c3.Id; ContainerName = c3.Name; Destination = "/var/lib/postgresql/data"; ReadWrite = true } ]
            }
            {
                Name = "web_static_assets"
                Driver = "local"
                Mountpoint = "/var/lib/docker/volumes/web_static_assets/_data"
                CreatedAt = "2026-11-26T10:12:00Z"
                SizeBytes = Some (380L * mib)
                SizeText = "380 MB"
                Links = Some 1
                IsAnonymous = false
                IsUnused = false
                AttachedContainers = [ { ContainerId = c1.Id; ContainerName = c1.Name; Destination = "/usr/share/nginx/html"; ReadWrite = true } ]
            }
            {
                Name = anonHash
                Driver = "local"
                Mountpoint = sprintf "/var/lib/docker/volumes/%s/_data" anonHash
                CreatedAt = "2026-11-20T08:00:00Z"
                SizeBytes = Some (620L * mib)
                SizeText = "620 MB"
                Links = Some 0
                IsAnonymous = true
                IsUnused = true
                AttachedContainers = []
            }
        ]

        let hostResources : HostResourceSnapshot = {
            CollectedAtUtc = DateTimeOffset.UtcNow.ToString("o")
            SourceKind = ResourceSourceKind.LinuxHost
            EngineOs = "Ubuntu 24.04 LTS"
            DockerRootDir = "/var/lib/docker"
            EngineCpuCount = Some 8
            EngineMemTotalBytes = Some (16L * gib)
            Disk = Some {
                MountPoint = "/"
                TotalBytes = 256L * gib
                UsedBytes = 98L * gib
                AvailableBytes = 158L * gib
                UsedPercent = 38.3
                IsHostReferenceOnly = false
            }
            Memory = Some {
                TotalBytes = 16L * gib
                UsedBytes = 4L * gib
                AvailableBytes = 12L * gib
                UsedPercent = 25.0
                IsEngineVmEstimate = false
            }
            SystemDf = [
                { CategoryType = "Images"; TotalCount = 5; ActiveCount = 4; SizeBytes = 628L * mib; ReclaimableBytes = 130L * mib; ReclaimableText = "130MB (20%)" }
                { CategoryType = "Local Volumes"; TotalCount = 3; ActiveCount = 2; SizeBytes = 3L * gib + 400L * mib; ReclaimableBytes = 620L * mib; ReclaimableText = "620MB (18%)" }
                { CategoryType = "Build Cache"; TotalCount = 4; ActiveCount = 0; SizeBytes = 420L * mib; ReclaimableBytes = 420L * mib; ReclaimableText = "420MB (100%)" }
            ]
            ContainerLogs = [
                { ContainerId = c1.Id; ContainerName = c1.Name; LogDriver = "json-file"; LogPath = c1.LogPath; LogMaxSize = "10m"; LogMaxFile = "3"; LogSizeBytes = Some (4L * mib) }
                { ContainerId = c2.Id; ContainerName = c2.Name; LogDriver = "json-file"; LogPath = c2.LogPath; LogMaxSize = ""; LogMaxFile = ""; LogSizeBytes = Some (18L * mib) }
                { ContainerId = c3.Id; ContainerName = c3.Name; LogDriver = "json-file"; LogPath = c3.LogPath; LogMaxSize = "10m"; LogMaxFile = "3"; LogSizeBytes = Some (8L * mib) }
                { ContainerId = c4.Id; ContainerName = c4.Name; LogDriver = "json-file"; LogPath = c4.LogPath; LogMaxSize = "10m"; LogMaxFile = "3"; LogSizeBytes = Some (2L * mib) }
            ]
        }

        let sampleLogs =
            String.concat Environment.NewLine [
                "2026/11/29 12:30:01 [notice] 1#1: using the \"epoll\" event method"
                "2026/11/29 12:30:01 [notice] 1#1: nginx/1.27.3"
                "2026/11/29 12:30:01 [notice] 1#1: start worker processes"
                "172.18.0.1 - - [29/Nov/2026:12:31:10 +0000] \"GET / HTTP/1.1\" 200 615 \"-\" \"Mozilla/5.0\""
                "172.18.0.1 - - [29/Nov/2026:12:31:15 +0000] \"GET /api/health HTTP/1.1\" 200 42 \"-\" \"curl/8.5.0\""
            ]

        {
            Containers = [ c1; c2; c3; c4; c5 ]
            Images = images
            Volumes = volumes
            Stats = stats
            HostResources = hostResources
            SampleLogText = sampleLogs
        }
