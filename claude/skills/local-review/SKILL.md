---
name: local-review
description: Claude Code の作業を LocalReview（lr コマンド）に PR として起票し、人がブラウザ画面に書いたコメントに返信するためのスキル。「PR 出して」「レビューしよう」「差分をレビューしたい」「lr を開いて」「レビュー画面のコメントを見て」といった文脈で使う。lr wait をバックグラウンドで待機させ、コメントやアーカイブが届くたびに対応して待機し直す。
---

# LocalReview でのレビュー

Claude はブランチの作業を `lr pr create` で PR として起票する。人はブラウザのレビュー画面で PR の差分の行範囲にコメントし、Claude はそのスレッドに `lr` コマンドで返信する。コメントとアーカイブは `lr wait` が受け取る。

`lr` は PATH の通った場所にある前提で使う。リポジトリを決めるコマンド（`lr pr create`、`lr pr list`、`lr threads`、`lr wait`）は、対象のリポジトリの作業ツリー（またはそのサブフォルダー）で実行する。PR ID やスレッド ID を指定するコマンドは、どのフォルダーで実行してもよい。

## 始め方

次の順に実行する。

1. `lr pr list` で、このリポジトリのアクティブな PR を確かめる。
2. 今のブランチ（Head）の PR がなければ `lr pr create` で起票する。あれば、Title と Description が今の内容と合っているか確かめ、合っていなければ `lr pr edit` で直す。アーカイブ済みの PR のブランチで作業を再開したときは、新しく起票せず `lr pr unarchive` で戻す。
3. `lr open <PR ID>` でレビュー画面を開く。
4. `lr threads --open` で、返事を待っているスレッドを受け取り、それぞれに返信する（「返信のしかた」）。
5. `lr wait` を Bash のバックグラウンド実行（`run_in_background: true`）で起動する（「lr wait の起動」）。

## 起票と書き換え

Title は1行で書く。Description は Markdown で書き、標準入力で渡す。区切りは引用符で囲み、本文中の `$` やバッククォートをそのまま送る。

```bash
lr pr create --base main --title "merge-base の取得を非同期にする" --body-file - <<'EOF'
（Description）
EOF
```

- `--base` に何を指定するかは、人の指示とリポジトリの運用に従う。分からなければ人に聞く
- `--head` を省略すると今のブランチになる
- 終了コード 5 は、同じ Head のアクティブな PR がすでにあることを表す。標準エラーに出た PR ID に対して `lr pr edit` を使う
- コードを直したら、Description が実態とずれていないか見直し、ずれていれば `lr pr edit <PR ID> --body-file -` で直す

## lr wait の起動

`lr wait` は、待ち受けるリポジトリで、人の新しい書き込みかアーカイブが届くと JSON を出力して終了する。

- 今のリポジトリだけを扱っているときは `lr wait` を起動する
- add-dir などで複数のリポジトリを扱っているときは、PR を起票したリポジトリをカンマで区切ってすべて渡す（`lr wait --repo C:\Source\app,C:\Source\tools`）。`--repo` は1回だけ書く

## lr wait が終了したら

終了の通知を受けたら次の順に進める。

1. 出力ファイルを読み、`events` の各イベントに対応する（「イベントの読み方」）。
2. 返事を待っているスレッドすべてに返信する。
3. 待ち受けているリポジトリにアクティブな PR が残っていれば、`lr wait` をもう一度バックグラウンドで起動する。

終了コードごとの対応。

| 終了コード | 対応 |
|---|---|
| 0 | 上の手順で対応し、待機し直す |
| 2 | サーバーが止まっている。`lr open <PR ID> --no-browser` を実行してから `lr wait` を起動し直す |
| 4 | 別の `lr wait` が同じリポジトリを待ち受けている。そのまま任せ、新しく起動しない |
| 1 | 標準エラーの内容を人に伝える |

応答を終える前に、アクティブな PR のあるリポジトリを `lr wait` が待ち受けていることを確かめる。`lr reply` の出力に「待機中の lr wait がありません」とあれば、すぐに起動する。

## イベントの読み方

```json
{
  "events": [
    {
      "type": "pull.archived",
      "pull": { "id": "p-5", "title": "ログの出力先を変える", "repository": "C:\\Source\\app" }
    },
    {
      "type": "thread.created",
      "pull": { "id": "p-7", "title": "merge-base の取得を非同期にする", "repository": "C:\\Source\\app" },
      "thread": {
        "id": "t-12",
        "pullId": "p-7",
        "file": "src/Review/DiffService.cs",
        "range": { "side": "new", "start": 42, "end": 48 },
        "code": "var mergeBase = ...",
        "outdated": false,
        "resolved": false,
        "messages": [ { "author": "human", "body": "null で落ちない？" } ]
      }
    }
  ]
}
```

| 項目 | 意味 |
|---|---|
| `type` | `thread.created`（新しいスレッド）、`thread.replied`（人の返信）、`thread.reopened`（解決済みを再び開いた）、`pull.archived`（人が PR をアーカイブした）、`pull.unarchived`（人が PR をアーカイブから戻した） |
| `pull` | 対象の PR。`repository` は PR を起票した作業ツリー |
| `file`, `range` | 対象のファイルと行範囲。`side` が `new` なら変更後、`old` なら変更前の行番号 |
| `code` | コメントした時点の対象コード |
| `outdated` | `true` なら、対象コードが今のファイルと違う。今のファイルを読み直してから答える |
| `messages` | やり取りのすべて。最後の発言に答える |

`pull.archived` を受け取ったら、その PR は閉じたものとして扱い、人にアーカイブされたことを伝える。その PR のスレッドには返信しない（アーカイブ済みの PR への返信は終了コード 6 で拒否される）。`pull.unarchived` を受け取ったら、その PR のレビューを再開する。

## 返信のしかた

本文はヒアドキュメントで標準入力に渡す。

```bash
lr reply t-12 <<'EOF'
merge-base が取れない場合は null を返すので、呼び出し側で既定ブランチの先頭に切り替えています。

`RangeService.GetLineAsync` の 120 行目です。
EOF
```

- 本文は Markdown で書く。画面に反映されるのは段落、箇条書き、太字、インラインコード、コードブロック
- コードの修正を頼まれたら、修正してから、何をどう変えたかを返信する
- 質問には、根拠にしたファイルと行を添えて答える
- ターミナルで人とスレッドについて話して結論が出たら、その結論も `lr reply` で同じスレッドに書く

## 使うコマンド

| コマンド | 用途 |
|---|---|
| `lr pr create --base <branch> --title <title> [--head <branch>] [--body <text> \| --body-file <path>]` | PR を起票する。`--body-file -` は標準入力から読む |
| `lr pr edit <PR ID> [--title <title>] [--body <text> \| --body-file <path>] [--base <branch>]` | Title、Description、Base を書き換える |
| `lr pr list [--archived \| --all]` | このリポジトリの PR を JSON で出す。既定はアクティブだけ |
| `lr pr show <PR ID>` | PR の詳細を JSON で出す |
| `lr pr unarchive <PR ID>` | アーカイブ済みの PR をアクティブに戻す |
| `lr open [<PR ID>] [--no-browser]` | 画面を開く。サーバーがなければ起動する |
| `lr threads [<PR ID>] [--open]` | スレッドを JSON で出す。PR ID を省略すると、このリポジトリのアクティブな PR すべて。`--open` は返事待ちのスレッドだけ |
| `lr wait [--repo <path>,<path>...]` | 人の新しい書き込みかアーカイブを待ち、届いたら JSON で出して終了する |
| `lr reply <threadId> [-m <本文>]` | スレッドに返信する。`-m` がなければ標準入力を本文にする |
| `lr status` | サーバーと `lr wait` の状態、このリポジトリの PR と返事待ちのスレッドの数を出す |

レビューの情報は、上のコマンドの出力だけから読む。
