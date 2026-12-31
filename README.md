# SnailPlayer

KT3 / KT4 と普通の音楽ファイルを、ゆっくり眺めながら聴くプレイヤー。Windows 版と iPhone・iPad 版があります。

- `src/`, `tests/`, `installer/` … Windows 版 (WinUI 3 / .NET)
- `ios/` … iPhone・iPad 版 (SwiftUI、iOS 17 以降)

## iPhone・iPad 版のビルド

Mac がなくても、GitHub Actions がクラウドの Mac でビルドします。
Actions タブの最新の「iOS」の実行から `SnailPlayer-ipa` をダウンロードしてください。
署名されていないので、[Sideloadly](https://sideloadly.io/) などで自分の Apple ID を使って入れます。

Mac でビルドするときは `ios/scripts/libs.sh` を実行してから、`ios` で `xcodegen` を実行して開きます。

## Windows 版のビルド

再生エンジンのバイナリはこのリポジトリに含まれていません。`build/get-engine.ps1` が、
YKSPlayer 2 (2.11.1) のインストール先から取り出します。そのあと `dotnet build SnailPlayer.slnx`。
インストーラーは `build/installer.ps1`（Inno Setup 7 が必要）。

## ライセンス

MIT。含まれるソフトウェアのライセンスは
[Windows 版](src/SnailPlayer.App/Assets/ThirdPartyNotices.txt) と [iOS 版](ios/App/Resources/ThirdPartyNotices.txt) の一覧にあります。
KT3 / KT4 の仕様: <https://github.com/KEITO00/kt3-format> （CC BY 4.0, keitodaze）
