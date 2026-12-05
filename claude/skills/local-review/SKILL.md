---
name: local-review
description: Claude Code の作業を LocalReview（lr コマンド）に PR として起票し、人がブラウザ画面でレビューを終えてアーカイブするまで待機するためのスキル。「PR 出して」「レビューしよう」「差分をレビューしたい」「lr を開いて」といった文脈で使う。lr wait をバックグラウンドで待機させ、アーカイブが届いたらその PR を閉じる。
---

# LocalReview でのレビュー

Claude はブランチの作業を `lr pr create` で PR として起票する。人はブラウザのレビュー画面で PR の差分を見て、見終わったらアーカイブする。人が PR の状態を変えると、`lr wait` が受け取る。

PR の状態は3つ。

| 状態 | 意味 |
|---|---|
| `active` | 人がローカルでレビューしている |
| `remote` | リモート PR。人がローカルのレビューを終え、GitHub などの PR（リモート PR）でレビューしている。PR は終わっていないので、Claude は待ち続け、指摘があれば同じ PR のままコードを直す |
| `archived` | 見終わった。読み取り専用 |

`lr` は PATH の通った場所にある前提で使う。リポジトリを決めるコマンド（`lr pr create`、`lr pr list`、`lr wait`）は、対象のリポジトリの作業ツリー（またはそのサブフォルダー）で実行する。PR ID を指定するコマンドは、どのフォルダーで実行してもよい。

## 始め方

次の順に実行する。

1. `lr pr list` で、このリポジトリのアーカイブ済みでない PR（`active` と `remote`）を確かめる。
2. 今のブランチ（Head）の PR がなければ `lr pr create` で起票する。あれば、Title と Description が今の内容と合っているか確かめ、合っていなければ `lr pr edit` で直す。アーカイブ済みの PR のブランチで作業を再開したときは、新しく起票せず `lr pr unarchive` で戻す。
3. `lr open <PR ID>` でレビュー画面を開く。
4. `lr wait` を Bash のバックグラウンド実行（`run_in_background: true`）で起動する（「lr wait の起動」）。

## 起票と書き換え

Title は1行で書く。Description は Markdown で書き、標準入力で渡す。区切りは引用符で囲み、本文中の `$` やバッククォートをそのまま送る。

```bash
lr pr create --base main --title "merge-base の取得を非同期にする" --body-file - <<'EOF'
（Description）
EOF
```

- `--base` に何を指定するかは、人の指示とリポジトリの運用に従う。分からなければ人に聞く
- `--head` を省略すると今のブランチになる
- 終了コード 5 は、同じ Head のアーカイブ済みでない PR がすでにあることを表す。標準エラーに出た PR ID に対して `lr pr edit` を使う
- コードを直したら、Description が実態とずれていないか見直し、ずれていれば `lr pr edit <PR ID> --body-file -` で直す

## lr wait の起動

`lr wait` は、待ち受ける PR で人が状態を変えると JSON を出力して終了する。待ち受けるのは、このセッションで起票した（または続きを引き受けた）PR だけ。ほかのセッションの PR は待ち受けない。

- 今のブランチの PR だけを扱っているときは、引数なしで `lr wait` を起動する。今の作業ツリーのブランチを Head にした PR を待ち受ける
- このセッションで複数の PR を扱っているとき（add-dir で別のリポジトリにも起票したなど）は、PR ID をカンマで区切ってすべて渡す（`lr wait --pull p-3,p-7`）。`--pull` は1回だけ書く

## lr wait が終了したら

終了の通知を受けたら次の順に進める。

1. 出力ファイルを読み、`events` の各イベントに対応する（「イベントの読み方」）。
2. 待ち受けた PR にアーカイブ済みでないもの（`active` か `remote`）が残っていれば、残っている PR で `lr wait` をもう一度バックグラウンドで起動する。

終了コードごとの対応。

| 終了コード | 対応 |
|---|---|
| 0 | 上の手順で対応し、待ち受けた PR にアーカイブ済みでないものが残っていれば待機し直す |
| 2 | サーバーが止まっている。`lr open <PR ID> --no-browser` を実行してから `lr wait` を起動し直す |
| 3 | 今のブランチを Head にした PR がない。待ち受ける PR を `--pull` で指定して起動し直す |
| 4 | 別の `lr wait` が同じ PR を待ち受けている。そのまま任せ、新しく起動しない |
| 1 | 標準エラーの内容を人に伝える |

応答を終える前に、このセッションのアーカイブ済みでない PR を `lr wait` が待ち受けていることを `lr status` で確かめる。「lr wait: p-7 を待機中」のように出るので、自分の PR が入っていなければ、すぐに起動する。

## イベントの読み方

```json
{
  "events": [
    {
      "type": "pull.archived",
      "pull": { "id": "p-5", "title": "ログの出力先を変える", "repository": "C:\\Source\\app" }
    }
  ]
}
```

| 項目 | 意味 |
|---|---|
| `type` | `pull.archived`（人が PR をアーカイブした）、`pull.remote`（人が PR をリモート PR にした）、`pull.activated`（人が PR をアクティブに戻した） |
| `pull` | 対象の PR。`repository` は PR を起票した作業ツリー |

`pull.archived` を受け取ったら、その PR は閉じたものとして扱い、人にアーカイブされたことを伝える。アーカイブ済みの PR は書き換えられない（`lr pr edit` は終了コード 6 で拒否される）。`pull.remote` を受け取ったら、ローカルのレビューが終わり、レビューがリモート PR に移ったと受け取る。PR は閉じず、人にリモート PR でのレビューを待つことを伝えて待ち続ける。`pull.activated` を受け取ったら、その PR のローカルのレビューを再開する。

## 使うコマンド

| コマンド | 用途 |
|---|---|
| `lr pr create --base <branch> --title <title> [--head <branch>] [--body <text> \| --body-file <path>]` | PR を起票する。`--body-file -` は標準入力から読む |
| `lr pr edit <PR ID> [--title <title>] [--body <text> \| --body-file <path>] [--base <branch>]` | Title、Description、Base を書き換える |
| `lr pr list [--archived \| --all]` | このリポジトリの PR を JSON で出す。既定はアーカイブ済み以外（`active` と `remote`） |
| `lr pr show <PR ID>` | PR の詳細を JSON で出す |
| `lr pr unarchive <PR ID>` | アーカイブ済みの PR をアクティブに戻す |
| `lr open [<PR ID>] [--no-browser]` | 画面を開く。サーバーがなければ起動する |
| `lr wait [--pull <PR ID>,<PR ID>...]` | 指定した PR（省略すると今のブランチの PR）で、人による状態の変化を待ち、届いたら JSON で出して終了する |
| `lr status` | サーバーの状態、このリポジトリで `lr wait` が待ち受けている PR、アクティブな PR とリモート PR の数を出す |

レビューの情報は、上のコマンドの出力だけから読む。
