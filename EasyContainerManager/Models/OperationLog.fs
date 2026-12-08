namespace EasyContainerManager.Models

open System
open System.Globalization
open System.IO
open Avalonia.Media
open Microsoft.Data.Sqlite
open EasyContainerManager

/// <summary>コンテナおよび Compose プロジェクトに対するユーザー操作履歴 1 件分のレコード。</summary>
type OperationLogEntry = {
    Id: int64
    ExecutedAt: string
    ContainerId: string
    ContainerName: string
    Operation: string
    Succeeded: bool
    Detail: string option
    FullDetail: string option
}

/// <summary>操作履歴の生成・整形・保持上限管理を行う純粋モジュール。</summary>
module OperationLog =
    /// <summary>コンテナごとの操作履歴保持上限件数。</summary>
    let maxEntriesPerContainer = 20

    /// <summary>失敗時詳細メッセージの最大文字数。</summary>
    let maxDetailLength = 200

    /// <summary>失敗時全文ログの最大文字数。</summary>
    let maxFullDetailLength = 8000

    let private trimOrEmpty (value: string) =
        if isNull value then "" else value.Trim()

    /// <summary>失敗時詳細テキストの改行を除去してトリミング・長さ制限する。</summary>
    let sanitizeDetail (raw: string option) : string option =
        match raw with
        | None -> None
        | Some text when String.IsNullOrWhiteSpace(text) -> None
        | Some text ->
            let cleaned =
                text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim()
            if String.IsNullOrWhiteSpace(cleaned) then None
            elif cleaned.Length <= maxDetailLength then Some cleaned
            else Some(cleaned.Substring(0, maxDetailLength - 3).TrimEnd() + "...")

    /// <summary>失敗時全文ログを改行保持のままトリミング・長さ制限する。</summary>
    let sanitizeFullDetail (raw: string option) : string option =
        match raw with
        | None -> None
        | Some text when String.IsNullOrWhiteSpace(text) -> None
        | Some text ->
            let normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim()
            if String.IsNullOrWhiteSpace(normalized) then None
            elif normalized.Length <= maxFullDetailLength then Some normalized
            else Some(normalized.Substring(0, maxFullDetailLength - 3).TrimEnd() + "...")

    /// <summary>UI コンテナ操作名を正規化された操作キーへ変換する。</summary>
    let mapContainerAction (action: string) : string =
        match action with
        | "起動" -> "start"
        | "停止" -> "stop"
        | "再起動" -> "restart"
        | "削除" -> "remove"
        | "強制削除" -> "force_remove"
        | other -> trimOrEmpty other

    /// <summary>UI Compose 操作名を正規化された操作キーへ変換する。</summary>
    let mapComposeAction (action: string) : string =
        match action with
        | "起動" -> "compose_up"
        | "停止" -> "compose_down"
        | "再起動" -> "compose_restart"
        | other -> trimOrEmpty other

    /// <summary>Compose プロジェクト用の操作履歴ターゲット ID を生成する。</summary>
    let composeTargetId (projectId: string) : string =
        sprintf "compose:%s" (trimOrEmpty projectId)

    /// <summary>新規の操作履歴レコードを構築する。</summary>
    let createEntry (executedAtUtc: DateTimeOffset) (containerId: string) (containerName: string) (operation: string) (succeeded: bool) (detail: string option) : OperationLogEntry =
        {
            Id = 0L
            ExecutedAt = executedAtUtc.ToUniversalTime().ToString("o")
            ContainerId = trimOrEmpty containerId
            ContainerName = trimOrEmpty containerName
            Operation = trimOrEmpty operation
            Succeeded = succeeded
            Detail = sanitizeDetail detail
            FullDetail = sanitizeFullDetail detail
        }

    let private compareEntriesDesc (a: OperationLogEntry) (b: OperationLogEntry) =
        let tsCmp =
            match DateTimeOffset.TryParse(a.ExecutedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                  DateTimeOffset.TryParse(b.ExecutedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) with
            | (true, dtA), (true, dtB) -> compare dtB dtA
            | _ -> String.CompareOrdinal(b.ExecutedAt, a.ExecutedAt)
        if tsCmp <> 0 then tsCmp else compare b.Id a.Id

    /// <summary>操作履歴を新しい順（日時降順・ID降順）に並べ替える。</summary>
    let sortNewestFirst (entries: OperationLogEntry list) : OperationLogEntry list =
        entries |> List.sortWith compareEntriesDesc

    /// <summary>指定コンテナ ID に一致する操作履歴を新しい順で抽出する。</summary>
    let filterForContainer (containerId: string) (entries: OperationLogEntry list) : OperationLogEntry list =
        let targetId = trimOrEmpty containerId
        if String.IsNullOrWhiteSpace(targetId) then []
        else
            entries
            |> List.filter (fun entry -> String.Equals(entry.ContainerId, targetId, StringComparison.OrdinalIgnoreCase))
            |> sortNewestFirst

    /// <summary>コンテナごとの保持件数を上限までに切り詰める。</summary>
    let trimPerContainer (maxPerContainer: int) (entries: OperationLogEntry list) : OperationLogEntry list =
        let cap = max 0 maxPerContainer
        entries
        |> List.groupBy (fun entry -> (trimOrEmpty entry.ContainerId).ToLowerInvariant())
        |> List.collect (fun (_, group) ->
            group
            |> sortNewestFirst
            |> List.truncate cap)
        |> sortNewestFirst

    /// <summary>新しい履歴を追加し、コンテナごとの保持上限を適用する。</summary>
    let appendAndTrim (maxPerContainer: int) (newEntry: OperationLogEntry) (existing: OperationLogEntry list) : OperationLogEntry list =
        newEntry :: existing |> trimPerContainer maxPerContainer

    /// <summary>正規化された操作キーを現在の表示言語向けラベルへ翻訳する。</summary>
    let operationLabel (languageCode: string) (operation: string) : string =
        match operation with
        | "start" -> Localization.translate languageCode "コンテナ起動" "Start container"
        | "stop" -> Localization.translate languageCode "コンテナ停止" "Stop container"
        | "restart" -> Localization.translate languageCode "コンテナ再起動" "Restart container"
        | "remove" -> Localization.translate languageCode "コンテナ削除" "Delete container"
        | "force_remove" -> Localization.translate languageCode "コンテナ強制削除 (rm -f)" "Force delete container (rm -f)"
        | "exec" -> Localization.translate languageCode "コンテナ接続 (exec)" "Enter container (exec)"
        | "compose_up" -> Localization.translate languageCode "Compose 起動" "Compose up"
        | "compose_down" -> Localization.translate languageCode "Compose 停止" "Compose down"
        | "compose_restart" -> Localization.translate languageCode "Compose 再起動" "Compose restart"
        | other -> other

    /// <summary>生エラーログから定番のエラー原因と対処方法の案内文（タイトル, 本文）を推定する。</summary>
    let diagnoseError (languageCode: string) (rawDetail: string) : (string * string) option =
        if String.IsNullOrWhiteSpace(rawDetail) then None
        else
            let lower = rawDetail.ToLowerInvariant()
            let hasAny (patterns: string list) =
                patterns |> List.exists (fun p -> lower.Contains(p))
            let loc ja en = Localization.translate languageCode ja en
            if hasAny [
                "external compose provider"
                "compose provider"
                "docker: 'compose' is not a docker command"
                "'compose' is not a docker command"
                "unknown shorthand flag: 'f' in -f"
            ] || (hasAny [ "podman-compose"; "docker-compose"; "nerdctl compose"; "compose" ]
                  && hasAny [ "not found"; "not installed"; "no such file"; "executable file not found"; "cannot find"; "見つかりません"; "インストールされていません" ]) then
                Some(
                    loc "Compose プロバイダが見つかりません" "Compose provider not found",
                    loc
                        "docker compose プラグイン、podman-compose、または nerdctl compose 等の Compose プロバイダがインストールされ PATH に通っているか確認してください。"
                        "Verify that a Compose provider (docker compose plugin, podman-compose, or nerdctl compose) is installed and available on PATH.")
            elif hasAny [
                "permission denied"
                "access is denied"
                "operation not permitted"
                "got permission denied while trying to connect"
                "アクセス権限"
                "実行権限"
            ] then
                Some(
                    loc "アクセス権限が不足しています" "Insufficient permissions",
                    loc
                        "現在のユーザーが docker グループに所属しているか、またはコンテナエンジンのソケットへのアクセス権限があるか確認してください。"
                        "Check that the current user belongs to the docker group or has permission to access the container engine socket.")
            elif hasAny [
                "cannot connect to the docker daemon"
                "is the docker daemon running"
                "cannot connect to podman"
                "docker_engine"
                "daemon is not running"
                "unable to connect"
                "コンテナエンジンが起動していません"
            ] || (lower.Contains("podman machine") && hasAny [ "not running"; "stopped"; "start" ]) then
                Some(
                    loc "コンテナエンジンに接続できません" "Cannot connect to container engine",
                    loc
                        "Docker Desktop・Docker Engine・Podman machine または containerd サービスが起動しているか確認してください。"
                        "Ensure Docker Desktop, Docker Engine, Podman machine, or the containerd service is running.")
            elif hasAny [
                "port is already allocated"
                "address already in use"
                "ports are not available"
            ] || (lower.Contains("bind:") && lower.Contains("already in use")) then
                Some(
                    loc "ポートが既に使用されています" "Port is already in use",
                    loc
                        "指定されたホストポートが他のコンテナやアプリで使用中です。競合するプロセスを停止するか公開ポート番号を変更してください。"
                        "The requested host port is used by another container or application. Stop the conflicting process or change the published port.")
            elif hasAny [
                "cannot remove a running container"
                "removal of container"
                "container is in use"
                "停止済みコンテナのみ"
            ] || (lower.Contains("is running") && hasAny [ "stop"; "force"; "remove" ]) then
                Some(
                    loc "実行中または状態の不整合により削除できません" "Cannot remove running or inconsistent container",
                    loc
                        "コンテナを先に停止するか、状態が不明なコンテナの場合は確認ダイアログから強制削除（rm -f）を実行してください。"
                        "Stop the container first, or use Force delete (rm -f) from the confirmation prompt if its state is unknown.")
            elif hasAny [
                "host key verification failed"
                "known_hosts"
                "permission denied (publickey"
                "ssh exited with code"
                "could not resolve hostname"
            ] then
                Some(
                    loc "SSH 接続・認証エラー" "SSH connection or authentication error",
                    loc
                        "ターミナルから対象ホストへ手動 SSH 接続して known_hosts に登録し、秘密鍵または ssh-agent の設定を確認してください。"
                        "Connect manually via SSH from your terminal to add the host to known_hosts, and check your private key or ssh-agent.")
            elif hasAny [
                "timed out"
                "context deadline exceeded"
                "タイムアウト"
            ] then
                Some(
                    loc "コマンドがタイムアウトしました" "Command timed out",
                    loc
                        "コンテナエンジンまたはネットワークの応答が遅延しています。エンジンの負荷状態や接続先ホストの疎通を確認してください。"
                        "The container engine or network responded too slowly. Check engine load and remote host reachability.")
            elif hasAny [
                "pull access denied"
                "manifest unknown"
                "repository does not exist"
                "authentication required"
                "no such image"
            ] then
                Some(
                    loc "イメージが見つからないか取得権限がありません" "Image not found or pull unauthorized",
                    loc
                        "イメージ名・タグの綴りを確認し、プライベートレジストリの場合は事前に CLI でログインしてください。"
                        "Verify the image name and tag, and sign in via the CLI beforehand if using a private registry.")
            else
                None

    /// <summary>ISO 8601 時刻をローカル時刻の短縮表示（MM/dd HH:mm:ss）に整形する。</summary>
    let formatTimestamp (isoTimestamp: string) : string =
        if String.IsNullOrWhiteSpace(isoTimestamp) then ""
        else
            match DateTimeOffset.TryParse(isoTimestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) with
            | true, dt -> dt.LocalDateTime.ToString("MM/dd HH:mm:ss")
            | _ -> isoTimestamp

    /// <summary>成否に応じた結果記号（✓ / ✗）を返す。</summary>
    let statusMark (succeeded: bool) : string =
        if succeeded then "✓" else "✗"

/// <summary>UI の操作履歴リスト表示用モデル。</summary>
type OperationLogDisplayItem(entry: OperationLogEntry, languageCode: string) =
    let fullDetailText =
        match entry.FullDetail, entry.Detail with
        | Some fd, _ when not (String.IsNullOrWhiteSpace(fd)) -> fd
        | _, Some d when not (String.IsNullOrWhiteSpace(d)) -> d
        | _ -> ""
    let diagnosis = OperationLog.diagnoseError languageCode fullDetailText

    /// <summary>元の操作履歴エントリ。</summary>
    member _.Entry = entry

    /// <summary>整形済みの実行日時文字列。</summary>
    member _.ExecutedAtText = OperationLog.formatTimestamp entry.ExecutedAt

    /// <summary>ローカライズ済みの操作名文字列。</summary>
    member _.OperationText = OperationLog.operationLabel languageCode entry.Operation

    /// <summary>操作が成功したかどうか。</summary>
    member _.Succeeded = entry.Succeeded

    /// <summary>成否記号（✓ または ✗）。</summary>
    member _.ResultMark = OperationLog.statusMark entry.Succeeded

    /// <summary>成否に応じた表示色ブラシ。</summary>
    member _.ResultBrush : IBrush =
        if entry.Succeeded then Brushes.SeaGreen else Brushes.Crimson

    /// <summary>一覧表示用の要約詳細文字列。</summary>
    member _.Detail = entry.Detail |> Option.defaultValue ""

    /// <summary>全文ログ文字列（改行保持）。</summary>
    member _.FullDetail = fullDetailText

    /// <summary>失敗詳細を表示するかどうか。</summary>
    member _.HasDetail = not (String.IsNullOrWhiteSpace(fullDetailText))

    /// <summary>推定原因タイトル（該当なし時は空文字）。</summary>
    member _.ErrorCauseTitle = diagnosis |> Option.map fst |> Option.defaultValue ""

    /// <summary>推定対処方法（該当なし時は空文字）。</summary>
    member _.ErrorGuidance = diagnosis |> Option.map snd |> Option.defaultValue ""

    /// <summary>原因・対処案内が存在するかどうか。</summary>
    member _.HasErrorGuidance = diagnosis.IsSome

    /// <summary>一覧内インライン表示用の案内テキスト。</summary>
    member _.ErrorGuidanceBannerText =
        match diagnosis with
        | Some (title, guidance) -> sprintf "💡 %s: %s" title guidance
        | None -> ""

    /// <summary>コピーボタンのツールチップ・ラベル。</summary>
    member _.CopyButtonLabel = Localization.translate languageCode "コピー" "Copy"

    /// <summary>全文表示ボタンのツールチップ・ラベル。</summary>
    member _.ExpandButtonLabel = Localization.translate languageCode "全文表示" "Expand"

    /// <summary>クリップボードへコピーする整形済みテキスト。</summary>
    member this.CopyPayload =
        let header = sprintf "[%s] %s (%s)" this.ExecutedAtText this.OperationText this.ResultMark
        let parts = ResizeArray<string>()
        parts.Add(header)
        if not (String.IsNullOrWhiteSpace(entry.ContainerName)) then
            parts.Add(entry.ContainerName)
        match diagnosis with
        | Some (title, guidance) -> parts.Add(sprintf "%s: %s" title guidance)
        | None -> ()
        if not (String.IsNullOrWhiteSpace(fullDetailText)) then
            parts.Add(fullDetailText)
        String.concat Environment.NewLine parts

/// <summary>共有 SQLite データベース上で operation_log テーブルを管理するリポジトリ。</summary>
[<AbstractClass; Sealed>]
type OperationLogRepository private () =

    static let ensureTables (connection: SqliteConnection) =
        let sql = """
            CREATE TABLE IF NOT EXISTS operation_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                executed_at TEXT NOT NULL,
                container_id TEXT NOT NULL,
                container_name TEXT NOT NULL,
                operation TEXT NOT NULL,
                succeeded INTEGER NOT NULL,
                detail TEXT,
                full_detail TEXT
            );
            CREATE INDEX IF NOT EXISTS IX_operation_log_container ON operation_log(container_id, executed_at DESC, id DESC);
        """
        use cmd = new SqliteCommand(sql, connection)
        cmd.ExecuteNonQuery() |> ignore
        let mutable hasFullDetail = false
        use pragmaCmd = new SqliteCommand("PRAGMA table_info(operation_log);", connection)
        use reader = pragmaCmd.ExecuteReader()
        while reader.Read() do
            if not (reader.IsDBNull(1)) && String.Equals(reader.GetString(1), "full_detail", StringComparison.OrdinalIgnoreCase) then
                hasFullDetail <- true
        if not hasFullDetail then
            use alterCmd = new SqliteCommand("ALTER TABLE operation_log ADD COLUMN full_detail TEXT;", connection)
            alterCmd.ExecuteNonQuery() |> ignore

    static let readEntry (reader: SqliteDataReader) : OperationLogEntry =
        let detail =
            if reader.IsDBNull(6) then None
            else
                let text = reader.GetString(6)
                if String.IsNullOrWhiteSpace(text) then None else Some text
        let fullDetail =
            if reader.FieldCount > 7 && not (reader.IsDBNull(7)) then
                let text = reader.GetString(7)
                if String.IsNullOrWhiteSpace(text) then detail else Some text
            else detail
        {
            Id = reader.GetInt64(0)
            ExecutedAt = if reader.IsDBNull(1) then "" else reader.GetString(1)
            ContainerId = if reader.IsDBNull(2) then "" else reader.GetString(2)
            ContainerName = if reader.IsDBNull(3) then "" else reader.GetString(3)
            Operation = if reader.IsDBNull(4) then "" else reader.GetString(4)
            Succeeded = not (reader.IsDBNull(5)) && reader.GetInt32(5) <> 0
            Detail = detail
            FullDetail = fullDetail
        }

    /// <summary>operation_log テーブルおよびインデックスを初期化する。</summary>
    static member Initialize() =
        try
            let dir = Path.GetDirectoryName(ComposeRepository.DatabasePath)
            if not (String.IsNullOrWhiteSpace(dir)) && not (Directory.Exists(dir)) then
                Directory.CreateDirectory(dir) |> ignore
            use connection = new SqliteConnection(ComposeRepository.ConnectionString)
            connection.Open()
            ensureTables connection
        with _ -> ()

    /// <summary>ユーザー操作を 1 件記録し、同一コンテナの履歴を直近上限件数以内にトリミングする。</summary>
    static member Record(containerId: string, containerName: string, operation: string, succeeded: bool, ?detail: string, ?executedAtUtc: DateTimeOffset, ?maxEntries: int) =
        try
            if not (String.IsNullOrWhiteSpace(containerId)) && not (String.IsNullOrWhiteSpace(operation)) then
                let dir = Path.GetDirectoryName(ComposeRepository.DatabasePath)
                if not (String.IsNullOrWhiteSpace(dir)) && not (Directory.Exists(dir)) then
                    Directory.CreateDirectory(dir) |> ignore
                let entry =
                    OperationLog.createEntry
                        (defaultArg executedAtUtc DateTimeOffset.UtcNow)
                        containerId
                        containerName
                        operation
                        succeeded
                        detail
                let limit = max 1 (defaultArg maxEntries OperationLog.maxEntriesPerContainer)
                use connection = new SqliteConnection(ComposeRepository.ConnectionString)
                connection.Open()
                ensureTables connection
                use tx = connection.BeginTransaction()
                try
                    let insertSql = """
                        INSERT INTO operation_log (executed_at, container_id, container_name, operation, succeeded, detail, full_detail)
                        VALUES (@executedAt, @containerId, @containerName, @operation, @succeeded, @detail, @fullDetail);
                    """
                    use insCmd = new SqliteCommand(insertSql, connection, tx)
                    insCmd.Parameters.AddWithValue("@executedAt", entry.ExecutedAt) |> ignore
                    insCmd.Parameters.AddWithValue("@containerId", entry.ContainerId) |> ignore
                    insCmd.Parameters.AddWithValue("@containerName", entry.ContainerName) |> ignore
                    insCmd.Parameters.AddWithValue("@operation", entry.Operation) |> ignore
                    insCmd.Parameters.AddWithValue("@succeeded", if entry.Succeeded then 1 else 0) |> ignore
                    insCmd.Parameters.AddWithValue("@detail", match entry.Detail with Some d -> box d | None -> box DBNull.Value) |> ignore
                    insCmd.Parameters.AddWithValue("@fullDetail", match entry.FullDetail with Some fd -> box fd | None -> box DBNull.Value) |> ignore
                    insCmd.ExecuteNonQuery() |> ignore

                    let trimSql = """
                        DELETE FROM operation_log
                        WHERE container_id = @containerId COLLATE NOCASE
                          AND id NOT IN (
                              SELECT id FROM operation_log
                              WHERE container_id = @containerId COLLATE NOCASE
                              ORDER BY executed_at DESC, id DESC
                              LIMIT @limit
                          );
                    """
                    use trimCmd = new SqliteCommand(trimSql, connection, tx)
                    trimCmd.Parameters.AddWithValue("@containerId", entry.ContainerId) |> ignore
                    trimCmd.Parameters.AddWithValue("@limit", limit) |> ignore
                    trimCmd.ExecuteNonQuery() |> ignore

                    tx.Commit()
                with _ ->
                    try tx.Rollback() with _ -> ()
        with _ -> ()

    /// <summary>指定コンテナの操作履歴を新しい順で取得する。</summary>
    static member GetByContainerId(containerId: string, ?limit: int) : OperationLogEntry list =
        try
            if String.IsNullOrWhiteSpace(containerId) then []
            else
                OperationLogRepository.Initialize()
                let maxRows = max 1 (defaultArg limit OperationLog.maxEntriesPerContainer)
                use connection = new SqliteConnection(ComposeRepository.ConnectionString)
                connection.Open()
                let sql = """
                    SELECT id, executed_at, container_id, container_name, operation, succeeded, detail, full_detail
                    FROM operation_log
                    WHERE container_id = @containerId COLLATE NOCASE
                    ORDER BY executed_at DESC, id DESC
                    LIMIT @limit;
                """
                use cmd = new SqliteCommand(sql, connection)
                cmd.Parameters.AddWithValue("@containerId", containerId.Trim()) |> ignore
                cmd.Parameters.AddWithValue("@limit", maxRows) |> ignore
                use reader = cmd.ExecuteReader()
                let entries = ResizeArray<OperationLogEntry>()
                while reader.Read() do
                    entries.Add(readEntry reader)
                entries |> Seq.toList
        with _ -> []

    /// <summary>記録されているすべての操作履歴を新しい順で取得する。</summary>
    static member GetAll() : OperationLogEntry list =
        try
            OperationLogRepository.Initialize()
            use connection = new SqliteConnection(ComposeRepository.ConnectionString)
            connection.Open()
            let sql = """
                SELECT id, executed_at, container_id, container_name, operation, succeeded, detail, full_detail
                FROM operation_log
                ORDER BY executed_at DESC, id DESC;
            """
            use cmd = new SqliteCommand(sql, connection)
            use reader = cmd.ExecuteReader()
            let entries = ResizeArray<OperationLogEntry>()
            while reader.Read() do
                entries.Add(readEntry reader)
            entries |> Seq.toList
        with _ -> []
