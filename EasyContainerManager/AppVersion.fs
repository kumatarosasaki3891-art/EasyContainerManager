namespace EasyContainerManager

open System
open System.Reflection

/// <summary>アプリケーション共通のバージョン定義とフォールバック解決を提供するモジュール。</summary>
module AppVersion =
    /// <summary>アセンブリ情報やリモート定義が未取得の場合に使用する共通フォールバックバージョン。</summary>
    [<Literal>]
    let FallbackVersion = "1.4.0"

    /// <summary>現在のアプリケーションバージョン（アセンブリ情報優先、未取得時は FallbackVersion）。</summary>
    let current : string =
        let asm = Assembly.GetExecutingAssembly()
        if not (isNull asm) && asm.GetName().Name = "EasyContainerManager" then
            let v = asm.GetName().Version
            if isNull v then FallbackVersion
            else sprintf "%d.%d.%d" v.Major v.Minor (max 0 v.Build)
        else
            FallbackVersion

    /// <summary>リモート取得済みバージョンを優先し、未取得・空文字の場合は FallbackVersion を返す。</summary>
    let resolveLatestDisplay (remoteLatest: string option) : string =
        match remoteLatest with
        | Some v when not (String.IsNullOrWhiteSpace(v)) -> v.Trim()
        | _ -> FallbackVersion
