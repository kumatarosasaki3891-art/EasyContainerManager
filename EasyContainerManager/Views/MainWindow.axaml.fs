namespace EasyContainerManager.Views

open System
open System.Diagnostics
open System.IO
open System.Threading.Tasks
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.Notifications
open Avalonia.Input.Platform
open Avalonia.Interactivity
open Avalonia.Markup.Xaml
open Avalonia.Media.Imaging
open Avalonia.Platform.Storage
open Avalonia.Threading
open EasyContainerManager
open EasyContainerManager.Models
open EasyContainerManager.Services
open EasyContainerManager.ViewModels

/// <summary>メイン画面のウィンドウとボタン操作・ファイルピッカー・通知表示を仲介するクラス。</summary>
type MainWindow () as this = 
    inherit Window ()

    let mutable notificationSubscription: IDisposable option = None
    let mutable autoExportTriggered = false

    do
        this.InitializeComponent()

        // 指定ボタンの Click イベントに ViewModel のアクションを紐付けるヘルパー
        let onClick name action =
            this.FindControl<Button>(name).Click.Add(fun _ ->
                match this.DataContext with
                | :? MainViewModel as viewModel -> action viewModel
                | _ -> ())

        let onMenu name action =
            let item = this.FindControl<MenuItem>(name)
            if not (isNull item) then
                item.Click.Add(fun _ ->
                    match this.DataContext with
                    | :? MainViewModel as viewModel -> action viewModel
                    | _ -> ())

        // トップバー操作
        onClick "RefreshButton" (fun viewModel -> viewModel.RefreshAsync() |> Async.StartImmediate)
        onClick "DismissErrorBannerButton" (fun viewModel -> viewModel.DismissErrorBanner())
        onClick "DismissAlertBannerButton" (fun viewModel -> viewModel.DismissAlertBanner())
        onClick "SpeakAlertBannerButton" (fun viewModel -> viewModel.ToggleSpeakAlertBanner())
        onClick "RefreshAssistantButton" (fun viewModel -> viewModel.RefreshAssistantAsync() |> Async.StartImmediate)
        onClick "SpeakAssistantButton" (fun viewModel -> viewModel.ToggleSpeakAssistant())
        onMenu "DevLoadDemoItem" (fun viewModel -> viewModel.LoadDemoDataForScreenshots())
        onMenu "DevRestoreRealItem" (fun viewModel -> viewModel.RestoreFromDemoData())
        onMenu "DevCaptureCurrentItem" (fun viewModel ->
            task {
                try
                    let dir = this.ScreenshotsDir()
                    let slug = DevToolsConfig.shortLangSlug viewModel.CurrentLanguageCode
                    let ts = DateTime.Now.ToString("yyyyMMdd_HHmmss")
                    let path = DevToolsConfig.ensureUniqueFilePath (Path.Combine(dir, $"store_{slug}_{ts}.png"))
                    do! this.CaptureCleanWindowToPngAsync viewModel path
                    viewModel.ShowDevScreenshotStatus(viewModel.FormatDevShotSaved(path))
                with ex ->
                    this.LogDevScreenshotError(ex)
                    viewModel.ShowDevScreenshotError($"PNG保存エラー: {ex.Message}")
            } |> ignore)
        onMenu "DevCaptureAllLanguagesItem" (fun viewModel ->
            this.CaptureAllLanguagesAsync viewModel false false |> ignore)
        onMenu "DevOpenFolderItem" (fun viewModel ->
            try
                let dir = this.ScreenshotsDir()
                Process.Start(ProcessStartInfo(FileName = dir, UseShellExecute = true)) |> ignore
            with ex ->
                this.LogDevScreenshotError(ex)
                viewModel.ShowDevScreenshotError($"フォルダを開けませんでした: {ex.Message}"))
        onClick "OpenMobileSessionDialogButton" (fun viewModel -> viewModel.OpenMobileSessionDialog())
        onClick "CloseMobileSessionDialogButton" (fun viewModel -> viewModel.CloseMobileSessionDialog())
        onClick "CloseMobileSessionDialogXButton" (fun viewModel -> viewModel.CloseMobileSessionDialog())
        onClick "StartMobileSessionButton" (fun viewModel -> viewModel.StartMobileSession())
        onClick "StopMobileSessionButton" (fun viewModel -> viewModel.StopMobileSession())
        onClick "ReissueMobileSessionButton" (fun viewModel -> viewModel.ReissueMobileSession())
        onClick "OpenFaqDialogButton" (fun viewModel -> viewModel.OpenFaqDialog())
        onClick "CloseFaqDialogButton" (fun viewModel -> viewModel.CloseFaqDialog())
        onClick "CloseFaqDialogXButton" (fun viewModel -> viewModel.CloseFaqDialog())
        onClick "OpenInfoDialogButton" (fun viewModel -> viewModel.OpenInfoDialog())
        onClick "CloseInfoDialogButton" (fun viewModel -> viewModel.CloseInfoDialog())
        onClick "CloseInfoDialogXButton" (fun viewModel -> viewModel.CloseInfoDialog())
        onClick "UpdateMasterDataButton" (fun viewModel -> viewModel.UpdateMasterDataAsync() |> Async.StartImmediate)
        onClick "OpenWebsiteButton" (fun viewModel -> viewModel.OpenWebsite())
        onClick "OpenInstagramButton" (fun viewModel -> viewModel.OpenInstagram())
        onClick "OpenLatestVersionButton" (fun viewModel -> viewModel.OpenLatestVersionPage())
        onClick "StartContainerEngineButton" (fun viewModel -> viewModel.StartContainerEngineAsync() |> Async.StartImmediate)

        // ボリューム操作（読み取り専用）
        onClick "RefreshVolumesButton" (fun viewModel -> viewModel.RefreshVolumesAsync() |> Async.StartImmediate)

        // コンテナ操作
        onClick "StartButton" (fun viewModel -> viewModel.StartSelectedAsync() |> Async.StartImmediate)
        onClick "StopButton" (fun viewModel -> viewModel.StopSelectedAsync() |> Async.StartImmediate)
        onClick "RestartButton" (fun viewModel -> viewModel.RestartSelectedAsync() |> Async.StartImmediate)
        onClick "EnterContainerButton" (fun viewModel -> viewModel.EnterContainerAsync() |> Async.StartImmediate)
        onClick "HostTerminalButton" (fun viewModel -> viewModel.OpenHostTerminal())
        onClick "RemoveContainerButton" (fun viewModel -> viewModel.RequestRemoveSelectedContainer())
        onClick "CancelForceRemoveButton" (fun viewModel -> viewModel.CancelForceRemoveContainer())
        onClick "ConfirmForceRemoveButton" (fun viewModel -> viewModel.ConfirmForceRemoveContainerAsync() |> Async.StartImmediate)
        onClick "CloseOperationLogDetailXButton" (fun viewModel -> viewModel.CloseOperationLogDetail())
        onClick "CloseOperationLogDetailButton" (fun viewModel -> viewModel.CloseOperationLogDetail())
        onClick "OpenInferenceDialogButton" (fun viewModel -> viewModel.OpenInferenceDialog())
        onClick "InferredServicesCardButton" (fun viewModel -> viewModel.OpenInferenceDialog())
        onClick "CloseInferenceDialogButton" (fun viewModel -> viewModel.CloseInferenceDialog())
        onClick "OpenDiagnosticsButton" (fun viewModel -> viewModel.OpenDiagnosticsDialog())
        onClick "CloseDiagnosticsDialogButton" (fun viewModel -> viewModel.CloseDiagnosticsDialog())
        onClick "RerunDiagnosticsButton" (fun viewModel -> viewModel.RunDiagnostics())
        onClick "InferenceDialogRunDiagnosticsButton" (fun viewModel ->
            viewModel.CloseInferenceDialog()
            viewModel.OpenDiagnosticsDialog())

        // イメージ操作
        onClick "PullImageButton" (fun viewModel -> viewModel.PullImageAsync() |> Async.StartImmediate)
        onClick "RemoveImageButton" (fun viewModel -> viewModel.RemoveSelectedImageAsync() |> Async.StartImmediate)

        // Compose操作
        onClick "RegisterComposeButton" (fun viewModel -> viewModel.RegisterComposeProject())
        onClick "StartComposeButton" (fun viewModel -> viewModel.StartComposeAsync() |> Async.StartImmediate)
        onClick "StopComposeButton" (fun viewModel -> viewModel.StopComposeAsync() |> Async.StartImmediate)
        onClick "RestartComposeButton" (fun viewModel -> viewModel.RestartComposeAsync() |> Async.StartImmediate)
        onClick "ComposeLogsButton" (fun viewModel -> viewModel.ShowComposeLogsAsync() |> Async.StartImmediate)
        onClick "ComposeTerminalButton" (fun viewModel -> viewModel.OpenComposeTerminal())
        onClick "OpenComposeBrowserButton" (fun viewModel -> viewModel.OpenComposeBrowser())
        onClick "RemoveComposeProjectButton" (fun viewModel -> viewModel.RemoveSelectedComposeProject())

        // SSH接続先管理
        onClick "SaveSshButton" (fun viewModel -> viewModel.SaveSshConnection())
        onClick "TestSshButton" (fun viewModel -> viewModel.TestSshConnectionAsync() |> Async.StartImmediate)
        onClick "ClearSshButton" (fun viewModel -> viewModel.ClearSshEditor())
        onClick "RemoveSshButton" (fun viewModel -> viewModel.RemoveSshConnection())
        this.Opened.Add(fun _ ->
            match this.DataContext with
            | :? MainViewModel as viewModel ->
                let manager = WindowNotificationManager(this, Position = NotificationPosition.TopRight, MaxItems = 3)
                notificationSubscription <- Some(viewModel.AlertRaised.Subscribe(fun (title, message) ->
                    manager.Show(Notification(title, message, NotificationType.Warning, TimeSpan.FromSeconds(8.0)))))
                if DevToolsConfig.AutoExportStoreScreenshots && not autoExportTriggered then
                    autoExportTriggered <- true
                    Dispatcher.UIThread.Post(fun () ->
                        this.CaptureAllLanguagesAsync viewModel true true |> ignore)
            | _ -> ())
        this.Closed.Add(fun _ ->
            notificationSubscription |> Option.iter (fun subscription -> subscription.Dispose())
            match this.DataContext with
            | :? IDisposable as viewModel -> viewModel.Dispose()
            | _ -> ())
        this.FindControl<Button>("BrowseSshKeyButton").Click.Add(fun _ ->
            match this.DataContext with
            | :? MainViewModel as viewModel ->
                async {
                    try
                        let options = FilePickerOpenOptions(Title = viewModel.PrivateKeyLabel, AllowMultiple = false)
                        let! files = this.StorageProvider.OpenFilePickerAsync(options) |> Async.AwaitTask
                        if files.Count > 0 then viewModel.NewSshKey <- files.[0].Path.LocalPath
                    with error -> viewModel.ReportFolderPickerError(error.Message)
                } |> Async.StartImmediate
            | _ -> ())
        this.FindControl<Button>("BrowseComposePathButton").Click.Add(fun _ ->
            match this.DataContext with
            | :? MainViewModel as viewModel ->
                async {
                    try
                        let options = FolderPickerOpenOptions()
                        options.Title <- viewModel.FolderPickerTitle
                        options.AllowMultiple <- false
                        let! folders = this.StorageProvider.OpenFolderPickerAsync(options) |> Async.AwaitTask
                        if folders.Count > 0 then
                            viewModel.NewComposePath <- folders.[0].Path.LocalPath
                    with ex -> viewModel.ReportFolderPickerError(ex.Message)
                }
                |> Async.StartImmediate
            | _ -> ())

    /// <summary>FAQ 項目横の音声読み上げボタン押下時に OS TTS をトグル再生する。</summary>
    member this.OnSpeakFaqClick(sender: obj, _: RoutedEventArgs) =
        match sender, this.DataContext with
        | :? Button as btn, (:? MainViewModel as viewModel) ->
            match btn.Tag with
            | :? FaqDisplayItem as item -> viewModel.ToggleSpeakFaq(item)
            | _ -> ()
        | _ -> ()

    member private this.CopyTextToClipboardAsync(text: string, onCopied: unit -> unit) =
        if not (String.IsNullOrWhiteSpace(text)) then
            async {
                try
                    let top = TopLevel.GetTopLevel(this)
                    if not (isNull top) && not (isNull top.Clipboard) then
                        do! ClipboardExtensions.SetTextAsync(top.Clipboard, text) |> Async.AwaitTask
                        onCopied ()
                with _ -> ()
            } |> Async.StartImmediate

    /// <summary>アシスタント推奨設定スニペットのコピーボタン押下時にクリップボードへ書き込む。</summary>
    member this.OnCopyAdviceSnippetClick(sender: obj, _: RoutedEventArgs) =
        match sender, this.DataContext with
        | :? Button as btn, (:? MainViewModel as viewModel) ->
            match btn.Tag with
            | :? string as snippet ->
                this.CopyTextToClipboardAsync(snippet, fun () -> viewModel.NotifySnippetCopied())
            | _ -> ()
        | _ -> ()

    /// <summary>操作履歴エントリのコピーボタン押下時にエラー内容と案内文をクリップボードへ書き込む。</summary>
    member this.OnCopyOperationLogClick(sender: obj, _: RoutedEventArgs) =
        match sender, this.DataContext with
        | :? Button as btn, (:? MainViewModel as viewModel) ->
            match btn.Tag with
            | :? OperationLogDisplayItem as item ->
                this.CopyTextToClipboardAsync(item.CopyPayload, fun () -> viewModel.NotifyOperationLogCopied())
            | _ -> ()
        | _ -> ()

    /// <summary>操作履歴エントリの全文表示ボタン押下時に詳細モーダルを開く。</summary>
    member this.OnExpandOperationLogClick(sender: obj, _: RoutedEventArgs) =
        match sender, this.DataContext with
        | :? Button as btn, (:? MainViewModel as viewModel) ->
            match btn.Tag with
            | :? OperationLogDisplayItem as item ->
                viewModel.OpenOperationLogDetail(item)
            | _ -> ()
        | _ -> ()

    /// <summary>操作履歴詳細モーダルのコピーボタン押下時に全文をクリップボードへ書き込む。</summary>
    member this.OnCopyOperationLogDetailClick(_sender: obj, _: RoutedEventArgs) =
        match this.DataContext with
        | :? MainViewModel as viewModel ->
            this.CopyTextToClipboardAsync(viewModel.OperationLogDetailCopyPayload, fun () -> viewModel.NotifyOperationLogCopied())
        | _ -> ()

    member private _.ScreenshotsDir() : string =
        let dir = DevToolsConfig.resolveScreenshotsDir DevToolsConfig.AutoExportOutputDir
        Directory.CreateDirectory(dir) |> ignore
        dir

    member private _.LogDevScreenshotError(ex: exn) =
        try
            let baseDir =
                if OperatingSystem.IsWindows() then
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EasyContainerManager")
                else
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "EasyContainerManager")
            Directory.CreateDirectory(baseDir) |> ignore
            let logPath = Path.Combine(baseDir, "dev_screenshot_error.log")
            let ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            File.AppendAllText(logPath, $"[{ts}]\n{ex}\n\n")
        with _ -> ()

    member private this.CaptureCleanWindowToPngAsync(vm: MainViewModel) (filePath: string) : Task<unit> =
        task {
            // メニュー Flyout が閉じてから DEBUG ボタンを非表示にする
            do! Task.Delay(150)

            do! Dispatcher.UIThread.InvokeAsync(fun () ->
                vm.SetDevControlsTemporarilyHidden(true)
                this.UpdateLayout())

            try
                do! Dispatcher.UIThread.InvokeAsync((fun () -> ()), DispatcherPriority.Render)
                do! Task.Delay(100)

                do! Dispatcher.UIThread.InvokeAsync(fun () ->
                    let captureRoot = this.FindControl<Border>("CaptureRoot")
                    let target : Control =
                        if not (isNull captureRoot) then captureRoot
                        else
                            match this.Content with
                            | :? Control as c -> c
                            | _ -> this

                    if target.Bounds.Width <= 0.0 || target.Bounds.Height <= 0.0 then
                        target.Measure(Size(this.Width, this.Height))
                        target.Arrange(Rect(0.0, 0.0, this.Width, this.Height))

                    let scale = max 1.0 this.RenderScaling
                    let wDip = max 1.0 (if target.Bounds.Width > 0.0 then target.Bounds.Width else this.ClientSize.Width)
                    let hDip = max 1.0 (if target.Bounds.Height > 0.0 then target.Bounds.Height else this.ClientSize.Height)
                    let pxW = max 1 (int (Math.Round(wDip * scale)))
                    let pxH = max 1 (int (Math.Round(hDip * scale)))
                    let dpi = 96.0 * scale

                    let dir = Path.GetDirectoryName(filePath)
                    if not (String.IsNullOrEmpty(dir)) then
                        Directory.CreateDirectory(dir) |> ignore

                    use rtb = new RenderTargetBitmap(PixelSize(pxW, pxH), Vector(dpi, dpi))
                    rtb.Render(target)
                    use fs = File.Create(filePath)
                    rtb.Save(fs, PngBitmapEncoderOptions.Default)
                    fs.Flush()

                    let fi = FileInfo(filePath)
                    if not fi.Exists || fi.Length = 0L then
                        failwith $"PNG file was not created or is empty: {filePath}")
            finally
                Dispatcher.UIThread.Post(fun () ->
                    vm.SetDevControlsTemporarilyHidden(false)
                    this.UpdateLayout())
        }

    member private this.CaptureAllLanguagesAsync(vm: MainViewModel) (loadDemoForAutoExport: bool) (exitWhenDone: bool) : Task<unit> =
        task {
            let origLang = vm.CurrentLanguageCode
            let wasDemo = vm.IsDemoModeActive
            try
                try
                    let dir = this.ScreenshotsDir()
                    if loadDemoForAutoExport && not wasDemo then
                        do! Dispatcher.UIThread.InvokeAsync(fun () ->
                            vm.LoadDemoDataForScreenshots()
                            this.UpdateLayout())

                    let slugs = Localization.languages |> Array.map (fun (code, _) -> DevToolsConfig.shortLangSlug code)
                    let batchIndex = DevToolsConfig.resolveNextBatchIndex dir slugs

                    for (code, _) in Localization.languages do
                        do! Dispatcher.UIThread.InvokeAsync(fun () ->
                            vm.SetUiLanguageForCapture(code)
                            this.UpdateLayout())
                        do! Task.Delay(140)
                        let slug = DevToolsConfig.shortLangSlug code
                        let fileName = DevToolsConfig.formatBatchFileName batchIndex slug
                        let outPath = DevToolsConfig.ensureUniqueFilePath (Path.Combine(dir, fileName))
                        do! this.CaptureCleanWindowToPngAsync vm outPath

                    do! Dispatcher.UIThread.InvokeAsync(fun () ->
                        vm.SetUiLanguageForCapture(origLang)
                        if loadDemoForAutoExport && not wasDemo then
                            vm.RestoreFromDemoData()
                        vm.ShowDevScreenshotStatus(vm.FormatDevShotAllSaved(Localization.languages.Length, dir)))

                    if exitWhenDone then
                        do! Task.Delay(120)
                        Dispatcher.UIThread.Post(fun () -> this.Close())
                with ex ->
                    this.LogDevScreenshotError(ex)
                    if exitWhenDone then
                        eprintfn "Auto-export failed: %O" ex
                        Environment.ExitCode <- 1
                        Dispatcher.UIThread.Post(fun () -> this.Close())
                    else
                        do! Dispatcher.UIThread.InvokeAsync(fun () ->
                            vm.SetUiLanguageForCapture(origLang)
                            vm.ShowDevScreenshotError($"PNG保存エラー: {ex.Message}"))
            finally
                vm.SetDevControlsTemporarilyHidden(false)
        }

    /// <summary>XAML からウィンドウの UI 要素を読み込む。</summary>
    member private this.InitializeComponent() =
        AvaloniaXamlLoader.Load(this)
