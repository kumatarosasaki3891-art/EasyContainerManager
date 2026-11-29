namespace EasyContainerManager

open System
open Avalonia
open EasyContainerManager.Services

/// <summary>アプリケーションのエントリーポイントを提供するモジュール。</summary>
module Program =

    /// <summary>Avalonia アプリケーションのビルダーを構成する。</summary>
    [<CompiledName "BuildAvaloniaApp">] 
    let buildAvaloniaApp () = 
        AppBuilder
            .Configure<App>()
            .WithInterFont()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .LogToTrace(areas = Array.empty)

    /// <summary>デスクトップライフタイムでアプリケーションを起動する。</summary>
    [<EntryPoint; STAThread>]
    let main argv =
        DevToolsConfig.parseCliArgs argv Environment.GetEnvironmentVariable
        buildAvaloniaApp().StartWithClassicDesktopLifetime(argv)
