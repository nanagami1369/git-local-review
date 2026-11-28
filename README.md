# LocalReview

Claude Code の作業を、本番の PR（GitHub / Azure DevOps）に出す前に、PR と同じ形でブラウザでレビューするツール。見終わった PR をアーカイブすると Claude Code に伝わる。

- Claude Code が Base と Head のブランチ、Title、Description を指定して PR を起票する
- 複数のリポジトリや worktree の PR を、1つの一覧で受け取る
- PR の差分をサイドバイサイドで見る。範囲は Head のコミット単位で選べる
- ファイルごとにレビューのステータス（Unreviewed / Reviewed / Pending / Rejected）を付ける
- 見終わった PR をアーカイブすると、待機中の Claude Code に伝わる
- ファイルを保存すると、画面の差分が自動で更新される

## 必要なもの

- Windows
- git
- .NET 10 SDK
- Claude Code

## インストール

リポジトリを clone して、`scripts\install.ps1` を実行する。

```powershell
git clone <このリポジトリの URL>
cd git-local-review
pwsh -ExecutionPolicy Bypass -File scripts\install.ps1
```

`install.ps1` は次を行う。

- ソースから lr をビルドし、`%LOCALAPPDATA%\Programs\LocalReview` に置く。別の場所に置くときは `-InstallDirectory <フォルダー>` を付ける
- そのフォルダーをユーザーの PATH に追加する
- スキルを `~\.claude\skills\local-review` にコピーする
- 作業ツリー単位だった以前のデータ（`%LOCALAPPDATA%\LocalReview\instances`）があれば削除する

入れたら、新しいターミナルで `lr --version` を実行して確かめる。

## 更新

`git pull` してから、`install.ps1` をもう一度実行する。起動中の lr があれば、先に `lr stop` で止める。

## 使い方

Claude Code に「PR 出して」「レビューしよう」と頼む。Claude Code が `lr pr create` で PR を起票し、`lr open` でレビュー画面を開き、`lr wait` でアーカイブを待ち受ける。

画面では次の操作をする。

1. PR 一覧から PR を選ぶ
2. 「概要」タブで Description を読む
3. 「ファイル」タブで、左の一覧からファイルを選び、差分を見る。範囲（変更前 → 変更後）は Head のコミットから選べる
4. 一覧のマーカーから、ファイルのステータスを付ける
5. 見終わったら「アーカイブ」を押す。アーカイブした PR は読み取り専用になり、Claude Code にも伝わる。「アーカイブから戻す」で戻せる

ステータスは自分の進み具合の記録で、Claude Code には渡さない。

### コマンド

| コマンド | 内容 |
|---|---|
| `lr open [<PR ID>]` | レビュー画面を開く。PR ID を省略すると PR 一覧を開く。サーバーが止まっていれば起動する |
| `lr status` | サーバーと `lr wait` の状態、このリポジトリの PR の状況を表示する |
| `lr stop` | サーバーを止める |
| `lr pr create --base <ブランチ> --title <タイトル> [--head <ブランチ>] [--body <本文> \| --body-file <ファイル>]` | PR を起票する。`--head` を省略すると今のブランチ。`--body-file -` で標準入力から読む |
| `lr pr edit <PR ID> [--title] [--body \| --body-file] [--base]` | PR のタイトル、Description、Base を書き換える |
| `lr pr list [--archived \| --all]` | このリポジトリの PR を JSON で出す |
| `lr pr show <PR ID>` | PR の詳細を JSON で出す |
| `lr pr unarchive <PR ID>` | アーカイブ済みの PR をアクティブに戻す |
| `lr wait [--repo <フォルダー>,<フォルダー>...]` | 次のアーカイブ（またはアーカイブからの戻し）が来るまで待ち、JSON で出す。`--repo` を省略すると今のリポジトリが対象 |

サーバーはユーザーごとに1つ起動し、ブラウザも `lr wait` も接続していない状態が30分続くと自動で止まる。

## ビルド（開発者向け）

```powershell
dotnet build
dotnet test
```

設計は [docs/design.md](docs/design.md) にまとめている。

## サードパーティのライセンス

UI のシンタックスハイライトに highlight.js（BSD-3-Clause）と highlightjs-cshtml-razor（CC0-1.0）を、Markdown のプレビューに markdown-it（MIT）を含めている。ライセンス表示は [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) にまとめている。
