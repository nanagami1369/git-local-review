# LocalReview

Claude Code が書いたコードを、GitHub や Azure DevOps で PR をレビューするのと同じように、push する前に手元のブラウザでレビューする。

![PR のファイルタブ。左にファイル一覧、右に左右に並べた差分](docs/images/files.png)

## Claude Code に「PR 出して」と頼む

作業中のブランチで Claude Code に頼むと、Claude Code がタイトルと Description を書いて、ブラウザで PR を開く。そのあと、あなたがレビューを終えるのを待つ。

![概要タブ。Claude Code が書いた Description](docs/images/overview.png)

## 分岐点から今までをまとめてレビューする

差分は、ブランチが分かれた地点から、作業ツリーの今の状態まで。コミットしていない変更も含む。Claude Code がファイルを書き換えると、画面の差分も更新される。

前回見たあとの変更だけを見たいときは、「変更前」でコミットを選ぶ。

![「変更前」で選べるコミットの一覧](docs/images/range.png)

## 見たファイルに Reviewed を付けながら進める

ファイルごとに Reviewed / Pending / Rejected を付けて、どこまで見たかを残す。GitHub の Viewed と同じく、内容が変わったファイルは未レビューに戻る。付けたステータスは自分用のメモで、Claude Code には見えない。

## 直してほしいことは Claude Code に伝える

コードを選んで Ctrl+Shift+C を押すと、場所とコードがコピーされる。Claude Code に貼って、直してほしいことを書く。直した分は差分に反映される。

## レビューが終わったらアーカイブする

右上の「アーカイブ」を押す。この PR を待っていた Claude Code に通知が届き、待機が終わる。

GitHub や Azure DevOps に本番の PR を出すときは、タイトルと Description をコピーして使う。Approve とマージは、そちらで行う。

## PR は1つの一覧に並ぶ

別のリポジトリや worktree で動いている Claude Code の PR も、同じ一覧に並ぶ。

![PR 一覧](docs/images/pull-list.png)

## GitHub に出したあとも手元で追いかける

「設定」で「リモート PR を使う」をオンにして、PR を「リモート PR にする」。Claude Code はその PR を待ち続け、GitHub のレビューを受けて直した分も、ここの同じ PR で見られる。

## 必要なもの

- Windows
- git
- .NET 10 SDK（インストール時にソースからビルドする）
- Claude Code

## インストール

```powershell
git clone https://github.com/nanagami1369/git-local-review.git
cd git-local-review
pwsh -ExecutionPolicy Bypass -File scripts\install.ps1
```

スクリプトがビルドして、PATH に追加する。入るのは `lr` コマンドと、Claude Code が `lr` で PR を出すためのスキル。

新しいターミナルで `lr --version` が動けば、Claude Code に「PR 出して」と頼める。

<details>
<summary>インストール先と更新</summary>

`lr` は `%LOCALAPPDATA%\Programs\LocalReview` に、スキルは `~\.claude\skills\local-review` に入る。`lr` を別の場所に置くときは、`install.ps1` に `-InstallDirectory <フォルダー>` を付ける。

更新は、`git pull` してから `install.ps1` をもう一度実行する。lr が起動していれば、先に `lr stop` で止める。

</details>

<details>
<summary>コマンド一覧</summary>

ふだんは Claude Code がスキルを通して実行する。自分で使うのは主に `lr open` と `lr stop`。

| コマンド | 内容 |
|---|---|
| `lr open [<PR ID>]` | レビュー画面を開く。PR ID を省略すると PR 一覧を開く。サーバーが止まっていれば起動する |
| `lr status` | サーバーと `lr wait` の状態、このリポジトリのアクティブな PR とリモート PR の数を表示する |
| `lr stop` | サーバーを止める |
| `lr pr create --base <ブランチ> --title <タイトル> [--head <ブランチ>] [--body <本文> \| --body-file <ファイル>]` | PR を作る。`--head` を省略すると今のブランチ。`--body-file -` で標準入力から読む |
| `lr pr edit <PR ID> [--title] [--body \| --body-file] [--base]` | PR のタイトル、Description、Base を変える |
| `lr pr list [--archived \| --all]` | このリポジトリの PR を JSON で出す。既定はアーカイブ済み以外 |
| `lr pr show <PR ID>` | PR の詳細を JSON で出す |
| `lr pr unarchive <PR ID>` | アーカイブ済みの PR をアクティブに戻す |
| `lr wait [--pull <PR ID>,<PR ID>...]` | 指定した PR の状態が変わるまで待ち、JSON で出す。`--pull` を省略すると、今の作業ツリーのブランチの PR を待つ |

サーバーはユーザーごとに1つ。ブラウザも `lr wait` もつながっていない状態が30分続くと、自動で止まる。PR とステータスは保存されているので、`lr open` で続きから再開できる。

</details>

## ライセンス

[MIT License](LICENSE)

UI には、シンタックスハイライト用に highlight.js（BSD-3-Clause）と highlightjs-cshtml-razor（CC0-1.0）を、Markdown の表示用に markdown-it（MIT）を同梱している。ライセンス表示は [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) にある。

## 開発

```powershell
dotnet build
dotnet test
```

設計は [docs/design.md](docs/design.md) にある。スクリーンショットには [CodingShare](https://github.com/nanagami1369/CodingShare) のリポジトリを使っている。
