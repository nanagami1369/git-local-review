# LocalReview

ローカルの git の差分を、Azure DevOps や GitHub の PR のようにブラウザでレビューするツール。行範囲に書いたコメントに Claude Code がスレッドで返信する。

- Base → Compare の範囲を選び、サイドバイサイドで差分を見る
- ファイルごとにレビューのステータス（Unreviewed / Reviewed / Pending / Rejected）を付ける
- 行範囲にコメントし、Claude Code とスレッドでやり取りする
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

入れたら、新しいターミナルで `lr --version` を実行して確かめる。

## 更新

`git pull` してから、`install.ps1` をもう一度実行する。起動中の lr があれば、先に `lr stop` で止める。

## 使い方

レビューしたい作業ツリーで、Claude Code に「レビューしよう」と頼む。Claude Code が `lr open` でレビュー画面を開き、`lr wait` でコメントを待ち受ける。

画面では次の操作をする。

1. 上部で Base と範囲（変更前 → 変更後）を選ぶ
2. 左の一覧からファイルを選び、差分を見る
3. 行番号をクリック（Shift+クリックやドラッグで範囲）して、コメントを書く
4. Claude Code の返信を読み、返信するか「解決」を押す
5. 一覧のマーカーから、ファイルのステータスを付ける

ステータスは自分の進み具合の記録で、Claude Code には渡さない。

### コマンド

| コマンド | 内容 |
|---|---|
| `lr open` | レビュー画面を開く。サーバーが止まっていれば起動する |
| `lr status` | サーバーと `lr wait` の状態を表示する |
| `lr stop` | サーバーを止める |
| `lr threads [--open]` | スレッドの一覧を JSON で出す |
| `lr wait` | 次のコメントが来るまで待ち、JSON で出す |
| `lr reply <スレッドID> -m <本文>` | スレッドに返信する。本文は標準入力からも渡せる |

サーバーは作業ツリーごとに1つ起動し、ブラウザも `lr wait` も接続していない状態が30分続くと自動で止まる。

## ビルド（開発者向け）

```powershell
dotnet build
dotnet test
```

設計は [docs/design.md](docs/design.md) にまとめている。
