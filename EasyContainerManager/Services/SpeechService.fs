namespace EasyContainerManager.Services

open System
open System.Diagnostics
open System.IO
open System.Text
open System.Threading.Tasks
open EasyContainerManager

/// <summary>OS 標準 TTS コマンドの組み立てと読み上げテキスト整形を行う純粋モジュール。</summary>
module SpeechCommand =

    /// <summary>絵文字（サロゲートペア）や制御文字を除去し、音声読み上げ向けのプレーンテキストへ整形する。</summary>
    let sanitizeForSpeech (text: string) : string =
        if String.IsNullOrWhiteSpace(text) then ""
        else
            let sb = StringBuilder(text.Length)
            let mutable i = 0
            while i < text.Length do
                let c = text.[i]
                if Char.IsHighSurrogate(c) then
                    // サロゲートペア（絵文字等）を読み飛ばす
                    if i + 1 < text.Length && Char.IsLowSurrogate(text.[i + 1]) then
                        i <- i + 2
                    else
                        i <- i + 1
                elif c = '\uFE0F' || c = '\u200D' then
                    i <- i + 1
                elif c = '\r' || c = '\n' then
                    sb.Append(' ') |> ignore
                    i <- i + 1
                elif Char.IsControl(c) then
                    i <- i + 1
                else
                    sb.Append(c) |> ignore
                    i <- i + 1
            let collapsed = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim()
            if collapsed.Length > 4000 then collapsed.Substring(0, 4000) else collapsed

    /// <summary>言語コード（例: "ja-JP", "en-US"）から短い言語プレフィックス（"ja", "en"）を抽出する。</summary>
    let languagePrefix (languageCode: string) : string =
        if String.IsNullOrWhiteSpace(languageCode) then "en"
        else
            let norm = languageCode.Trim().Replace('_', '-')
            let dash = norm.IndexOf('-')
            let p = if dash > 0 then norm.Substring(0, dash) else norm
            p.ToLowerInvariant()

    /// <summary>Windows 用（WinRT OneCore + System.Speech フォールバック）の ProcessStartInfo を生成する。</summary>
    let buildWindowsStartInfo (languageCode: string) (text: string) : ProcessStartInfo =
        let safeText = sanitizeForSpeech text
        let lang = if String.IsNullOrWhiteSpace(languageCode) then "en-US" else languageCode.Trim()
        let script = """
$ErrorActionPreference = 'Stop'
$text = $env:ECM_TTS_TEXT
$lang = $env:ECM_TTS_LANG
if ([string]::IsNullOrWhiteSpace($text)) { exit 0 }
$exact = if ($lang) { $lang.Trim().ToLowerInvariant() } else { "" }
$prefix = ($exact -split '[-_]')[0]
$spoken = $false

function Get-WinRtSpeechReady {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    [Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media.SpeechSynthesis, ContentType = WindowsRuntime] | Out-Null
    return ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
}

function Find-WinRtVoice($targetExact, $targetPrefix) {
    $voices = [Windows.Media.SpeechSynthesis.SpeechSynthesizer]::AllVoices
    $v = if ($targetExact) { $voices | Where-Object { $_.Language.ToLowerInvariant() -eq $targetExact } | Select-Object -First 1 } else { $null }
    if (-not $v -and $targetPrefix) {
        $v = $voices | Where-Object {
            $vl = $_.Language.ToLowerInvariant()
            $vl -eq $targetPrefix -or $vl.StartsWith($targetPrefix + "-")
        } | Select-Object -First 1
    }
    return $v
}

function Invoke-WinRtSpeak($asTask, $voice, $t) {
    $synth = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer
    try {
        if ($voice) { $synth.Voice = $voice }
        $op = $synth.SynthesizeTextToStreamAsync($t)
        $task = $asTask.MakeGenericMethod([Windows.Media.SpeechSynthesis.SpeechSynthesisStream]).Invoke($null, @($op))
        $winStream = $task.GetAwaiter().GetResult()
        $netStream = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($winStream)
        $ms = New-Object System.IO.MemoryStream
        $netStream.CopyTo($ms)
        $ms.Position = 0
        $player = New-Object System.Media.SoundPlayer $ms
        $player.PlaySync()
        $player.Dispose()
        $ms.Dispose()
        $netStream.Dispose()
        $winStream.Dispose()
    } finally {
        $synth.Dispose()
    }
}

function Find-SapiVoice($synth, $targetExact, $targetPrefix) {
    $enabled = $synth.GetInstalledVoices() | Where-Object { $_.Enabled }
    $v = if ($targetExact) { $enabled | Where-Object { $_.VoiceInfo.Culture.Name.ToLowerInvariant() -eq $targetExact } | Select-Object -First 1 } else { $null }
    if (-not $v -and $targetPrefix) {
        $v = $enabled | Where-Object {
            $cl = $_.VoiceInfo.Culture.Name.ToLowerInvariant()
            $cl -eq $targetPrefix -or $cl.StartsWith($targetPrefix + "-")
        } | Select-Object -First 1
    }
    return $v
}

function Invoke-SapiSpeak($synth, $voice, $t) {
    try {
        if ($voice) { $synth.SelectVoice($voice.VoiceInfo.Name) }
        $synth.Speak($t)
    } finally {
        $synth.Dispose()
    }
}

try {
    $asTask = Get-WinRtSpeechReady
    $matchVoice = Find-WinRtVoice $exact $prefix
    if (-not $matchVoice -and ($prefix -eq "tw" -or $prefix -eq "twi")) {
        $matchVoice = Find-WinRtVoice "ak-gh" "ak"
    }
    if ($matchVoice) {
        Invoke-WinRtSpeak $asTask $matchVoice $text
        $spoken = $true
    }
} catch {}

if (-not $spoken) {
    try {
        Add-Type -AssemblyName System.Speech
        $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
        $v = Find-SapiVoice $s $exact $prefix
        if (-not $v -and ($prefix -eq "tw" -or $prefix -eq "twi")) {
            $v = Find-SapiVoice $s "ak-gh" "ak"
        }
        if ($v) {
            Invoke-SapiSpeak $s $v $text
            $spoken = $true
        } else {
            $s.Dispose()
        }
    } catch {}
}

if (-not $spoken) {
    [Console]::Out.WriteLine("ECM_TTS_VOICE_FALLBACK")
    [Console]::Out.Flush()

    $asciiLetters = ([regex]::Matches($text, '[A-Za-z]')).Count
    $nonLatinScript = ([regex]::Matches($text, '[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af\u0400-\u04ff]')).Count
    $preferEnglish = (@("en", "fr", "de", "es", "it", "pt", "tw", "twi", "ak", "aka") -contains $prefix) -or ($asciiLetters -gt 0 -and $nonLatinScript -eq 0)

    if ($preferEnglish -and $prefix -ne "en") {
        try {
            $asTask = Get-WinRtSpeechReady
            $enVoice = Find-WinRtVoice "en-us" "en"
            if ($enVoice) {
                Invoke-WinRtSpeak $asTask $enVoice $text
                $spoken = $true
            }
        } catch {}

        if (-not $spoken) {
            try {
                Add-Type -AssemblyName System.Speech
                $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
                $enSapi = Find-SapiVoice $s "en-us" "en"
                if ($enSapi) {
                    Invoke-SapiSpeak $s $enSapi $text
                    $spoken = $true
                } else {
                    $s.Dispose()
                }
            } catch {}
        }
    }
}

if (-not $spoken) {
    try {
        $asTask = Get-WinRtSpeechReady
        Invoke-WinRtSpeak $asTask $null $text
        $spoken = $true
    } catch {}
}

if (-not $spoken) {
    Add-Type -AssemblyName System.Speech
    $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
    Invoke-SapiSpeak $s $null $text
}
"""
        let psi = ProcessStartInfo("powershell.exe")
        psi.UseShellExecute <- false
        psi.CreateNoWindow <- true
        psi.RedirectStandardOutput <- true
        psi.RedirectStandardError <- true
        psi.Environment.["ECM_TTS_TEXT"] <- safeText
        psi.Environment.["ECM_TTS_LANG"] <- lang
        psi.ArgumentList.Add("-NoProfile")
        psi.ArgumentList.Add("-NonInteractive")
        psi.ArgumentList.Add("-WindowStyle")
        psi.ArgumentList.Add("Hidden")
        psi.ArgumentList.Add("-Command")
        psi.ArgumentList.Add(script)
        psi

    /// <summary>Linux（直接または Flatpak ホスト経由）の OS TTS 候補リスト（spd-say / espeak-ng / espeak）を生成する。</summary>
    let buildLinuxCandidates (inFlatpak: bool) (languageCode: string) (text: string) : (string * ProcessStartInfo) list =
        let safeText = sanitizeForSpeech text
        let prefix = languagePrefix languageCode
        [ ("spd-say", FlatpakHost.createStartInfo inFlatpak "spd-say" None [] [ "-w"; "-l"; prefix; "--"; safeText ])
          ("espeak-ng", FlatpakHost.createStartInfo inFlatpak "espeak-ng" None [] [ "-v"; prefix; "--"; safeText ])
          ("espeak", FlatpakHost.createStartInfo inFlatpak "espeak" None [] [ "-v"; prefix; "--"; safeText ]) ]

    /// <summary>macOS 標準 `say` コマンド用の ProcessStartInfo を生成する。</summary>
    let buildMacStartInfo (text: string) : ProcessStartInfo =
        let safeText = sanitizeForSpeech text
        let psi = ProcessStartInfo("say")
        psi.UseShellExecute <- false
        psi.CreateNoWindow <- true
        psi.RedirectStandardOutput <- true
        psi.RedirectStandardError <- true
        psi.ArgumentList.Add(safeText)
        psi

/// <summary>OS 標準 TTS を使って非同期にテキストを読み上げ・停止制御するサービス。</summary>
type SpeechService() =
    let syncLock = obj ()
    let mutable activeProcess: Process option = None
    let mutable activeKey: string option = None
    let mutable playGeneration = 0L
    let stateChanged = Event<bool * string option>()
    let voiceFallbackOccurred = Event<string>()

    let triggerState () =
        let isSp, key = lock syncLock (fun () -> activeKey.IsSome, activeKey)
        try stateChanged.Trigger(isSp, key) with _ -> ()

    let stopInternal () =
        let procToKill =
            lock syncLock (fun () ->
                let p = activeProcess
                activeProcess <- None
                activeKey <- None
                playGeneration <- playGeneration + 1L
                p)
        procToKill
        |> Option.iter (fun p ->
            try
                if not p.HasExited then p.Kill(true)
            with _ -> ()
            try p.Dispose() with _ -> ())

    let findLinuxCommand (inFlatpak: bool) (cmdName: string) : bool =
        if inFlatpak then
            try
                let psi = FlatpakHost.createStartInfo true "sh" None [] [ "-c"; "command -v -- \"$1\" >/dev/null 2>&1"; "_"; cmdName ]
                use proc = new Process(StartInfo = psi)
                if proc.Start() then
                    if proc.WaitForExit(2000) then proc.ExitCode = 0
                    else
                        try if not proc.HasExited then proc.Kill(true) with _ -> ()
                        false
                else false
            with _ -> false
        else
            let pathEnv = Environment.GetEnvironmentVariable("PATH") |> Option.ofObj |> Option.defaultValue ""
            pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            |> Array.exists (fun dir ->
                try File.Exists(Path.Combine(dir.Trim('"'), cmdName)) with _ -> false)

    /// <summary>現在音声読み上げ中かどうか。</summary>
    member _.IsSpeaking = lock syncLock (fun () -> activeKey.IsSome)

    /// <summary>現在読み上げ中の識別キー。</summary>
    member _.ActiveKey = lock syncLock (fun () -> activeKey)

    /// <summary>読み上げ状態（IsSpeaking, ActiveKey）の変化通知イベント。</summary>
    member _.StateChanged = stateChanged.Publish

    /// <summary>指定言語の音声が見つからず既定の音声へフォールバックしたことを通知するイベント。</summary>
    member _.VoiceFallbackOccurred = voiceFallbackOccurred.Publish

    /// <summary>現在再生中の読み上げを停止する。</summary>
    member _.Stop() : unit =
        let wasSpeaking = lock syncLock (fun () -> activeKey.IsSome)
        stopInternal ()
        if wasSpeaking then triggerState ()

    /// <summary>指定キーの読み上げを開始またはトグル停止する。</summary>
    member this.ToggleSpeak(key: string, languageCode: string, text: string) : Result<bool, string> =
        let sameKey = lock syncLock (fun () -> activeKey = Some key)
        if sameKey then
            this.Stop()
            Ok false
        else
            let clean = SpeechCommand.sanitizeForSpeech text
            if String.IsNullOrWhiteSpace(clean) then
                Ok false
            else
                stopInternal ()
                try
                    let startInfoOpt =
                        if OperatingSystem.IsWindows() then
                            Some (SpeechCommand.buildWindowsStartInfo languageCode clean)
                        elif OperatingSystem.IsMacOS() then
                            Some (SpeechCommand.buildMacStartInfo clean)
                        elif OperatingSystem.IsLinux() then
                            let inFlatpak = FlatpakHost.isRunningInFlatpak()
                            SpeechCommand.buildLinuxCandidates inFlatpak languageCode clean
                            |> List.tryFind (fun (cmd, _) -> findLinuxCommand inFlatpak cmd)
                            |> Option.map snd
                        else
                            None

                    match startInfoOpt with
                    | None ->
                        triggerState ()
                        Error (Localization.translate languageCode
                            "音声読み上げエンジンが見つかりません（Linux では speech-dispatcher または espeak-ng が必要です）。"
                            "No OS text-to-speech engine was found (on Linux, install speech-dispatcher or espeak-ng).")
                    | Some psi ->
                        let proc = new Process(StartInfo = psi, EnableRaisingEvents = true)
                        if proc.Start() then
                            let myGen =
                                lock syncLock (fun () ->
                                    playGeneration <- playGeneration + 1L
                                    activeProcess <- Some proc
                                    activeKey <- Some key
                                    playGeneration)
                            triggerState ()
                            Task.Run(fun () ->
                                try
                                    let rec drainStdout () =
                                        match proc.StandardOutput.ReadLine() with
                                        | null -> ()
                                        | line ->
                                            if line.Contains("ECM_TTS_VOICE_FALLBACK", StringComparison.Ordinal) then
                                                let stillMine = lock syncLock (fun () -> playGeneration = myGen)
                                                if stillMine then
                                                    try voiceFallbackOccurred.Trigger(languageCode) with _ -> ()
                                            drainStdout ()
                                    let errTask = proc.StandardError.ReadToEndAsync()
                                    drainStdout ()
                                    proc.WaitForExit()
                                    try errTask.Wait(500) |> ignore with _ -> ()
                                with _ -> ()
                                let changed =
                                    lock syncLock (fun () ->
                                        if playGeneration = myGen then
                                            activeProcess <- None
                                            activeKey <- None
                                            true
                                        else false)
                                try proc.Dispose() with _ -> ()
                                if changed then triggerState ()
                            ) |> ignore
                            Ok true
                        else
                            proc.Dispose()
                            triggerState ()
                            Error "Failed to start text-to-speech process."
                with ex ->
                    triggerState ()
                    Error ex.Message

    interface IDisposable with
        member this.Dispose() = this.Stop()
