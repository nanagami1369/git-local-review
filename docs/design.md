# LocalReview 設計

Claude Code の作業を、本番の PR（GitHub / Azure DevOps）に出す前に、PR と同じ形で受け取ってレビューするためのツール。

- Claude Code がブランチを指定して PR を起票し、Title と Description で「何を、どういう意図でやったか」を書く
- ユーザーは PR の一覧から選んで差分を見て、行にコメントする。Claude Code はスレッドで返信し、コードや Description を直す
- 見終わった PR はユーザーがアーカイブする

サーバーはユーザーごとに1つ動かす。複数の worktree や、add-dir で複数のリポジトリにまたがる Claude Code のセッションが並行して作業していても、1つの一覧でまとめて受け取れる。どのブランチをチェックアウトしていても、任意のブランチの PR を見られる。

PR としての挙動（差分の取り方、Head の扱い、force push の後の比較）は GitHub の PR に合わせる。git 自体は二点比較も三点比較も持っていて PR の概念がないので、迷ったときは「GitHub ならどうなるか」で決める。Azure DevOps からは、更新（Update）単位で差分を見せる考え方だけを借りる。

## 1. 要件

### 機能要件

| # | 要件 |
|---|---|
| R1 | Claude Code が Base と Head のブランチ、Title、Description（Markdown）を指定して PR を起票する。Title、Description、Base は起票後も Claude Code が書き換えられる |
| R2 | PR は「アクティブ」と「アーカイブ済み」の2つの状態を持つ。UI の一覧は状態ごとに表示する |
| R3 | PR の差分を、Base との merge-base から Head までの変更としてファイルごとに表示する。Head がどこかの作業ツリーでチェックアウトされていれば、未コミットの変更も含める |
| R4 | 差分の範囲を、Head のコミット単位（更新）で「変更前 → 変更後」と選べる。デフォルトは「分岐点 → 最新」。rebase や force push で消えたコミットも、以前の Head として変更前に選べる |
| R5 | 差分の行範囲を選んでコメントするとスレッドができる。スレッドで Claude Code とやり取りし、UI からでもターミナルからでも同じ会話を続けられる |
| R6 | スレッドは「解決」にできる。解決済みのスレッドは再び開ける |
| R7 | ファイルごとにステータスを付ける。`Unreviewed` / `Reviewed` / `Pending` / `Rejected` の4種類で、デフォルトは `Unreviewed`。ステータスは PR ごとに持つ |
| R8 | ステータスを付けた後にそのファイルの内容が変わったら、`Unreviewed` に戻す |
| R9 | ファイルの内容が変わっても、コメントは「古いコードへのコメント（outdated）」として残す |
| R10 | PR をアーカイブできるのはユーザーだけ。アーカイブ済みの PR は読み取り専用になる。アーカイブから戻すのはユーザーも Claude Code もできる |
| R11 | 起動が軽い |
| R12 | 起動するサーバーはユーザーごとに1つまで。PR はリポジトリ（`git rev-parse --git-common-dir` の単位）に属する。同じ clone の worktree 同士は PR を共有し、別の clone は別のリポジトリとして扱う |

### AI に渡すもの

| 区分 | 内容 |
|---|---|
| 渡す | PR（Title、Description、Base、Head、状態）、スレッド（対象コード、コメント、やり取り、解決状態）、アーカイブとアーカイブからの戻し |
| 渡さない | ファイルのステータス |
| 作らない | Approve / Reject / Merge の機能 |

- **Approve と Merge を作らない理由**：このツールは本番の PR の前段。ここで Approve しても意味がなく、マージは本番の PR で行う
- **ステータスを渡さない理由**：ステータスはレビュー途中の仮の判断。ユーザーが一度「良い」と思ったファイルに後から問題が見つかることはよくある。AI がステータスを確定した合意として扱うと、「さっき良いと言った」と扱われ、判断を覆しにくくなる。これを避けるため、仮の判断は渡さない
- **アーカイブを渡す理由**：アーカイブは「この PR は見終わった」という事実で、仮の判断ではない。Claude Code が待つのをやめ、その件を閉じたと分かるように渡す

### 制約

- Windows 専用
- C# で実装する
- サプライチェーン攻撃への備えとして、外部依存を最小限にする（第9節）

## 2. 全体構成

```
┌─────────────┐   HTTP + SSE   ┌──────────────────────┐   git CLI
│ ブラウザ     │◀──────────────▶│ lr サーバー           │──────────▶ リポジトリ（複数）
│ レビュー画面 │                │ ユーザーごとに         │
└─────────────┘                │ 1プロセス             │──────────▶ %LOCALAPPDATA%\LocalReview
                               └──────────────────────┘            （状態の保存先）
                                         ▲ HTTP
                                         │
┌─────────────┐  Bash で実行   ┌──────────┴───────────┐
│ Claude Code │───────────────▶│ lr コマンド           │
│ （複数可）   │◀── 標準出力 ───│ （薄いクライアント）   │
└─────────────┘                └──────────────────────┘
```

- 実行ファイルは `lr.exe` の1つだけ。サーバーとしても、クライアントのコマンドとしても動く
- サーバーは ASP.NET Core minimal API を Native AOT でビルドする
- UI は素の HTML / CSS / JS。実行ファイルに埋め込んで配信する
- git の操作は `git` コマンドを直接呼ぶ

### 単位の整理

| 単位 | 持つもの |
|---|---|
| ユーザー | サーバー、PR の一覧、ID の採番 |
| リポジトリ（`--git-common-dir`） | ブランチ、PR |
| 作業ツリー | 未コミットの変更 |
| PR | 範囲の選択、スレッド、ステータス、Head の記録 |
| Claude Code のセッション | 待ち受けるリポジトリの集合（add-dir で複数になりうる） |

1つのブランチをチェックアウトできる作業ツリーは、同じリポジトリの中で1つだけ（git の制約）。そのため、Head の未コミットの変更がどの作業ツリーにあるかは `git worktree list` で一意に決まる。

## 3. Skill による利用の流れ

同梱の Skill（第8節）は、次の流れで lr を使う。

1. Claude Code のセッション中に「レビューしよう」「PR 出して」と言う
2. Claude Code が Skill に従って次を実行する
   1. `lr pr list`：このリポジトリで、Head が今のブランチのアクティブな PR を探す
   2. なければ `lr pr create` で起票する。あれば、必要に応じて `lr pr edit` で Title と Description を今の内容に合わせる
   3. `lr open <PR ID>`：サーバーがなければ起動し、ブラウザでその PR を開く
   4. `lr threads --open`：前回から返事をしていないスレッドを受け取り、返信する
   5. `lr wait` をバックグラウンドで実行する
3. ユーザーがブラウザで Description と差分を見て、コメントする
4. `lr wait` がコメントを出力して終了し、Claude Code が通知を受けて再開する
5. Claude Code が内容を読み、`lr reply` で返信する。必要ならコードを直してコミットし、Description も直す。もう一度 `lr wait` を実行する。以降 3〜5 を繰り返す
6. ユーザーが見終わったら PR をアーカイブする。`lr wait` がアーカイブを出力し、Claude Code はその件を閉じる
7. Claude Code のセッションを閉じると `lr wait` も終わる。サーバーは残る
8. サーバーは、ブラウザも `lr wait` も接続していない状態が30分続くと自動で終了する
9. 次のセッションでは 1 からやり直す。PR、スレッド、ステータスは保存されているので続きから再開できる。アーカイブ済みの PR のブランチで作業を再開するときは、Claude Code が `lr pr unarchive` で戻す

## 4. コマンド

| コマンド | 動作 | 主な利用者 |
|---|---|---|
| `lr open [<PR ID>]` | サーバーを起動（または再利用）してブラウザを開く。PR ID を省略すると一覧を開く。サーバーの準備ができたら終了する | ユーザー / Claude |
| `lr status` | サーバーの稼働状況、URL、`lr wait` が待ち受けているリポジトリ、このリポジトリのアクティブな PR と未返信スレッドの数を出す | ユーザー / Claude |
| `lr pr create --base <branch> [--head <branch>] --title <title> [--body <text> \| --body-file <path>]` | PR を起票する。`--head` の既定は今のブランチ。`--body-file -` で標準入力から読む | Claude |
| `lr pr edit <PR ID> [--title <title>] [--body <text> \| --body-file <path>] [--base <branch>]` | Title、Description、Base を書き換える。指定したものだけ変える | Claude |
| `lr pr list [--archived \| --all]` | このリポジトリの PR を JSON で出す。既定はアクティブだけ | Claude |
| `lr pr show <PR ID>` | PR の詳細（Title、Description、Base、Head、状態、スレッドの件数）を JSON で出す | Claude |
| `lr pr unarchive <PR ID>` | アーカイブ済みの PR をアクティブに戻す | Claude |
| `lr threads [<PR ID>] [--open]` | スレッドを JSON で出す。PR ID を省略すると、このリポジトリのアクティブな PR すべてが対象。`--open` は「未解決で、最後のメッセージがユーザー」のスレッドだけ | Claude |
| `lr wait [--repo <path>,<path>...]` | 対象のリポジトリで、Claude に未配信のイベントが来るまで待ち、来たら JSON で出して終了する。複数のリポジトリはカンマで区切って1つの `--repo` に渡す（コマンド解析の ConsoleAppFramework は、同じオプションを2回書くと最後の値だけを使うため）。`--repo` を省略すると今のリポジトリが対象 | Claude |
| `lr reply <threadId> [-m <本文>]` | 標準入力（または `-m`）の本文をスレッドに返信する | Claude |
| `lr stop` | サーバーを終了する | ユーザー |
| `lr serve` | サーバー本体。`lr open` が内部で起動する | 内部用 |

- オプション名は `gh pr create` / `gh pr edit` に合わせる。Claude Code が慣れている形にするため
- PR ID は `p-7`、スレッド ID は `t-12` の形で、サーバー全体で一意に採番する。PR ID とスレッド ID を指定するコマンドは、どのフォルダーで実行してもよい
- 「このリポジトリ」は、カレントフォルダーから `git rev-parse --git-common-dir` で求める

### `lr pr create` の規則

- Head はローカルのブランチ。Base はローカルのブランチか、リモート追跡ブランチ（`origin/main` など）
- Base と Head が同じブランチなら拒否する
- 同じリポジトリで、同じ Head のアクティブな PR は1つまで。すでにあれば、その PR ID を出して終了コード 5 で終わる（Claude Code は `lr pr edit` に切り替える）
- 同じ Head のアーカイブ済みの PR があるときは、起票したうえで「アーカイブ済みの PR p-3 が同じ Head にあります。続きなら lr pr unarchive を使えます」と1行添える
- Head は起票後に変えられない（GitHub と同じ）

出力例:

```
起票しました（p-7）: http://127.0.0.1:50249/pulls/p-7
```

### 終了コード

| コード | 意味 |
|---|---|
| 0 | 成功 |
| 1 | その他のエラー |
| 2 | サーバーが起動していない、または git リポジトリの外で実行した |
| 3 | 指定した PR またはスレッドが存在しない |
| 4 | 指定したリポジトリのどれかを、別の `lr wait` がすでに待ち受けている |
| 5 | 同じ Head のアクティブな PR がすでにある（`lr pr create`、`lr pr unarchive`） |
| 6 | PR がアーカイブ済みで変更できない（`lr pr edit`、`lr reply`） |

### `lr wait` の詳細

- サーバーに long-poll で接続し、レスポンスが来るまで待つ。期限は設けない
- 対象はリポジトリの集合。同じリポジトリを待ち受けられる `lr wait` は1つまで。対象が重なる2つ目は終了コード 4 で終わる。重ならなければ、別の Claude Code のセッションが別のリポジトリを同時に待ち受けられる
- イベントが来たら、1.5秒待ってその間のイベントもまとめて返す。返したイベントには配信済みフラグを立てる
- 起動した時点で未配信のイベントがあれば、すぐに返して終了する

出力例:

```json
{
  "events": [
    {
      "type": "thread.created",
      "pull": { "id": "p-7", "title": "merge-base の取得を非同期にする", "repository": "C:\\Source\\app" },
      "thread": {
        "id": "t-12",
        "file": "src/Review/DiffService.cs",
        "range": { "side": "new", "start": 42, "end": 48 },
        "code": "var mergeBase = await git.MergeBaseAsync(head, target);\n...",
        "outdated": false,
        "resolved": false,
        "messages": [
          { "author": "human", "body": "merge-base が取れないとき null で落ちない？" }
        ]
      }
    },
    {
      "type": "pull.archived",
      "pull": { "id": "p-5", "title": "ログの出力先を変える", "repository": "C:\\Source\\app" }
    }
  ]
}
```

| `type` | 発生するとき |
|---|---|
| `thread.created` | ユーザーが新しいスレッドを作った |
| `thread.replied` | ユーザーが既存のスレッドに返信した |
| `thread.reopened` | ユーザーが解決済みのスレッドを再び開いた |
| `pull.archived` | ユーザーが PR をアーカイブした |
| `pull.unarchived` | ユーザーが PR をアーカイブから戻した（Claude Code 自身が戻した場合は出さない） |

### `lr reply` の出力

```
返信しました（t-12）
```

そのスレッドのリポジトリを待ち受けている `lr wait` がないときは、次の1行を続けて出す。Claude Code はこの出力を必ず読むので、lr wait の再起動漏れに気づける。

```
注意: 待機中の lr wait がありません。次のコメントを受け取るには lr wait をバックグラウンドで起動してください。
```

## 5. UI

画面は「PR 一覧」と「PR 詳細」の2つ。

### PR 一覧

```
┌──────────────────────────────────────────────────────────────────┐
│ LocalReview   [アクティブ 3] [アーカイブ済み 12]          ● Claude 待機中 │
├──────────────────────────────────────────────────────────────────┤
│ C:\Source\app                                                    │
│   p-7  merge-base の取得を非同期にする   main ← feature/async   💬2 │
│   p-6  設定ファイルの読み込みを整理する   main ← refactor/config     │
│ C:\Source\tools                                                  │
│   p-4  バックアップの世代数を設定可能にする  main ← feature/gen   💬1 │
└──────────────────────────────────────────────────────────────────┘
```

- リポジトリごとにまとめ、リポジトリの中は更新日時の新しい順に並べる。リポジトリの見出しは作業ツリーのルートのパス（そのリポジトリで最後に起票した作業ツリー）
- 各行に PR ID、Title、Base ← Head、返事待ちのスレッド数（未解決で、最後のメッセージが Claude Code のもの。ユーザーが読むべき件数）を出す
- 差分の件数やステータスの進み具合は出さない。行ごとに git を呼ぶと一覧が重くなるため
- PR がなければ「PR はまだありません。Claude Code に『PR 出して』と頼むと起票されます」と出す
- リポジトリが見つからない（移動・削除した）PR も一覧に残し、「リポジトリが見つかりません」と添える

### PR 詳細

```
┌────────────────────────────────────────────────────────────────────────────┐
│ ← 一覧   p-7 merge-base の取得を非同期にする               [アーカイブ]  ● Claude 待機中 │
│ C:\Source\app   main ← feature/async                                        │
│ [概要] [ファイル]                                                            │
├────────────────────────────────────────────────────────────────────────────┤
│ 変更前 [f5f5ab3 initial (分岐点) ▾] → 変更後 [作業中の変更 ▾]   [リセット]      │
├───────────────────┬────────────────────────────────────────────────────────┤
│ ファイル一覧        │ src/Review/DiffService.cs                  [Reviewed ▾] │
│ ✓ DiffService.cs 2 │  変更前                      │  変更後                    │
│ · GitCli.cs        │ 40  var head = ...          │ 40  var head = ...          │
│ ? Program.cs   1   │ 41- var base = Find(...);   │ 41+ var mergeBase = await…  │
│ ✗ app.js           │                             │ ┌ スレッド t-12 ──────────┐ │
│                    │                             │ │ 人: merge-base が取れ…  │ │
│ 4ファイル           │                             │ │ Claude: 取れない場合は… │ │
│ Reviewed 1/4       │                             │ │ [返信] [解決]           │ │
│                    │                             │ └─────────────────────────┘ │
└───────────────────┴────────────────────────────────────────────────────────┘
```

- ヘッダーに PR ID、Title、リポジトリ、Base ← Head、[アーカイブ]（アーカイブ済みなら [戻す]）を出す
- タブは「概要」と「ファイル」。最初は「概要」を開く。Description を読んでから差分を見る流れにするため
- 「概要」タブは Description を表示する。Claude Code が Title や Description を書き換えたら SSE で再表示する
- 「ファイル」タブは範囲セレクター、ファイル一覧、差分表示で構成する
- アーカイブ済みの PR は上部に「アーカイブ済み（読み取り専用）」と出し、コメント、返信、解決、ステータスの変更をできなくする。差分とスレッドは見られる
- Head のブランチが消えていたら、最後に記録した Head のコミットで表示し、「Head のブランチが見つかりません」と添える

### Markdown の表示

Description、コメント、やり取りは、Markdown のうち次だけを表示に反映する。

| 要素 | Description | コメント・やり取り |
|---|---|---|
| 段落、箇条書き（番号付きを含む）、太字、インラインコード、コードブロック | ○ | ○ |
| 見出し、リンク | ○ | × |

- リンクは `http` / `https` だけを有効にし、新しいタブで開く
- HTML のタグはそのまま文字として表示する

### 範囲セレクター

```
変更前 [f5f5ab3 initial (分岐点) ▾] → 変更後 [作業中の変更 ▾]   [リセット]
```

Azure DevOps の「更新（Update）」に当たるものを、Head のコミット単位で選ぶ。Base は PR が持つので、範囲セレクターでは選ばない（変えるときは Claude Code が `lr pr edit --base` で変える）。

変更前 → 変更後 の順に依存させる。変更前を変えると、変更後は最新に戻る（空にはしないので、いつでも正しい差分が表示される）。

| 候補 | 変更前 | 変更後 |
|---|---|---|
| 分岐点（Base との merge-base） | ○ | × |
| Head のコミット列（merge-base → Head） | ○ | 変更前より新しいものだけ |
| 作業中の変更（Head がチェックアウトされているときだけ） | × | ○ |
| 以前の Head（rebase や force push で今のコミット列から外れたもの） | ○ | × |

- 最新は、作業中の変更があればそれ、なければ Head のコミット
- コミットは「短縮 SHA + コミットメッセージ」で表示する。分岐点には「分岐点」バッジ、以前の Head には記録した日時を添え、候補の末尾に「以前の Head」としてまとめる
- コミット列は first-parent だけを辿る（`git log --first-parent`）。新しい方から200件まで。各コミットにタグやブランチ名をラベルとして付ける
- 変更前が分岐点かコミット列のときは、GitHub / Azure DevOps の PR と同じく merge-base からの変更（三点比較）になる。選べるポイントはすべて Head の祖先なので、二点比較との違いを意識しなくてよい
- 変更前が以前の Head のときは、2つのコミットの単純な比較（二点比較）になる。GitHub で force push の後に出る「Compare」と同じ
- **PR ごとに記憶**：範囲の選択を PR ごとに保存し、次に開いたときに使う。保存したコミットが消えていたら、その部分だけデフォルトに戻す
- **リセット**：デフォルト（分岐点 → 最新）に戻す

### Head の記録

- サーバーは PR を起票したとき（`lr pr create`）と、範囲を解決するたび（UI で開く、`lr threads`、`lr wait` が返すスレッドの outdated の判定など）に、Head の SHA と merge-base を記録する。前回の記録と同じなら記録しない。記録は PR ごとに新しい方から50件まで残す
- 記録のうち、今の Head の祖先でなくなったものが「以前の Head」になる
- サーバーが止まっている間に rebase を何度しても、記録に残るのは止まる前に見た Head だけ。誰も見ていない途中の状態は要らないので、これで十分とする
- 以前の Head のコミットは、git の reflog から外れて gc されると取得できなくなる（既定では到達できないコミットの reflog は30日で期限切れ）。取得できない記録は候補に「取得できません」と出して選べなくする。リポジトリに独自の ref を作って守ることはしない（第12節 T5）

### ファイル一覧

- フォルダーのツリーで表示する。フォルダーが先、名前順。名前の変更は変更後のパスの位置に置く
- 子フォルダーが1つだけでファイルを持たないフォルダーは `src/Calc` のように1行にまとめる
- フォルダーはクリックで開閉でき、配下のファイル数を表示する。開閉状態は sessionStorage に保持する（タブを閉じるまで有効）
- 最初に開くファイルは、ツリーの一番上のファイル

### 差分表示

- 左に変更前、右に変更後を並べて表示する。上下に1列で並べる表示は作らない
- 変更のない行は左右の同じ高さに並べる。削除だけ・追加だけの行は、反対側を空欄にして高さをそろえる
- 左右のスクロールは連動させる
- 追加されたファイルは左側を空欄に、削除されたファイルは右側を空欄にする
- 名前の変更は `-M` で検出し、「旧名 → 新名」と表示する
- 作業中の変更を含むときは、未追跡のファイルも「追加」として表示する
- バイナリファイルは「バイナリ」とだけ表示する
- 前後の行は「さらに表示」で広げられる
- シンタックスハイライトを付ける（次の小節）
- ファイル一覧の幅と、差分の左右（変更前・変更後）の比率はドラッグで変えられる。値は保存しない（再読み込みでデフォルトに戻る）。境目のダブルクリックでもデフォルト（260px、半分ずつ）に戻せる

### シンタックスハイライト

- highlight.js で色を付ける。言語はファイルの拡張子（拡張子のないものはファイル名）で決め、highlight.js の別名で引けない拡張子（`.csproj` など）は対応表で補う。決まらないファイルは色なしで表示する
- 左右それぞれ、差分に出ている行を順につないでからハイライトする。複数行にまたがるコメントや文字列にも色が付く。大きなファイルで変更箇所の周辺だけを表示しているときは、表示している行だけで判定するので色がずれることがある
- highlight.js が返す HTML はそのまま DOM に入れない。DOMParser で読み、トークンの `span` のクラスとテキストだけを取り出して要素を組み直す。ファイルの中身がタグやスクリプトとして動くことはない
- 色は highlight.js のテーマを使わず、`app.css` のトークン（`--syntax-*`）で決める

### 差分の自動更新

- サーバーは、ブラウザで開いている PR について、次を `FileSystemWatcher` で監視する。差分が変わった可能性があれば SSE の `changes` イベントで UI に通知し、UI は変更の一覧と表示中のファイルを再取得する
  - リポジトリの共通フォルダー（`--git-common-dir`）の `refs/` 配下と `packed-refs`。コミット、rebase、fetch で範囲の解決結果が変わるため。worktree で作業していても共通フォルダーを見るので検出できる
  - Head をチェックアウトしている作業ツリーのファイルのうち、`git check-ignore` で除外されないもの。`bin/`、`obj/` などビルドの出力だけが変わったときは通知しない
  - 変更イベントの取りこぼし（`FileSystemWatcher` のバッファオーバーフロー）と、除外の判定の失敗。どこが変わったか分からないので通知する側に倒す
- 監視はブラウザで開いている PR のリポジトリと作業ツリーだけに張る。アクティブな PR すべてに張ると、PR が増えるほど監視が増えるため。どのブラウザからも開かれなくなったら外す
- Head をチェックアウトしている作業ツリーが変わったら（`git switch` で別の worktree に移したなど）、監視先を張り替える
- 最初の変更から0.5秒待ち、その間の変更をまとめて1回だけ判定する。保存やビルドで続けて起きる変更を1回の通知にするため
- `index`、`objects/` などは見ない。lr 自身が実行する git コマンドもここに書き込むので、見ると通知が止まらなくなる
- UI は再取得した一覧が前回と同じなら、一覧と範囲セレクターを作り直さない。開いているメニューとスクロール位置を保つため。差分も内容が同じなら再描画しない
- 再取得中に次の通知が来たら、終わってからもう1回だけ再取得する
- 「再読み込み」ボタンは残す。監視できない場合の手段として使う
- 監視で例外が出ても、サーバーは止めずに `server.log` に記録する

### 行範囲の選択とコメント

- 左右どちらかの列で、行番号をクリックで1行、Shift+クリックで範囲を選ぶ。行番号の上をドラッグしても選べる。範囲は1つの列の中に限る
- 選ぶとコメント欄が開く。左の列なら `old`、右の列なら `new` として記録する
- スレッドは、コメントした列の対象行の下に表示する
- 解決済みのスレッドは差分の中に表示しない。対象行の行番号の横に `✓` マーカーを出し、クリックでその場に展開する（「隠す」で戻す）。ファイルヘッダーの「解決済み n 件を表示」で全件を出し入れできる

### ステータス

- ファイル一覧の各行のステータスマーカー（`□` / `✓` / `…` / `✗`）にホバーするか、クリックしてメニューを開き、`Unreviewed` / `Reviewed` / `Pending` / `Rejected` から選ぶ。キーボードではマーカー上で Enter、↑↓で移動、Esc で閉じる
- ファイル一覧では各行の右端（ツリーの深さに関係なく同じ列）に記号で表示する。メニューはマーカーのすぐ右（ファイル一覧の外の差分側）に記号と名前で出し、ファイルツリーに重ならないようにする。フォルダーには配下の Reviewed の数（例: `1/3`）を出し、すべて Reviewed なら色を変える
- 一覧の上部に件数をステータスマーカーと同じ記号で短く出す（例: `✓ 1/6  … 1  ✗ 1`、名前付きの全文はツールチップ）。Pending と Rejected は 1 件以上あるときだけ出す。件数が増えても改行せず1行に収める。入りきらないときは行数の合計のほうを省略記号にする
- `Rejected` のファイルに理由を書く欄は作らない。理由を残したい場合はスレッドを使う

### Claude の待機状態

- PR 詳細では、その PR のリポジトリを待ち受けている `lr wait` があれば「Claude 待機中」、なければ「Claude 未接続」と出す
- PR 一覧では、`lr wait` が1つでも接続していれば「Claude 待機中」と出す

## 6. データ

### 保存先

`%LOCALAPPDATA%\LocalReview\` に置く。

```
%LOCALAPPDATA%\LocalReview\
  instance.json                       実行中サーバーの PID、ポート、トークン
  server.lock                         1インスタンスの保証（第7節）
  server.log
  pulls.json                          すべての PR（リポジトリの情報、Head の記録、範囲の選択を含む）と、PR ID の採番
  threads.json                        すべての PR のスレッドとメッセージ（スレッドは PR ID を持つ）と、スレッド ID の採番
  review.json                         PR ごとのファイルのステータスと、最後に開いたファイル
```

- PR はリポジトリをキー（`repositoryKey`）にして持つ。キーは、リポジトリの共通フォルダー（`git rev-parse --path-format=absolute --git-common-dir` の結果）のフルパスを正規化（大文字化、末尾の区切り文字を除去）した文字列の SHA-256 の先頭16桁
- ファイルを PR ごとに分けず、種類ごとに1つにまとめる。PR ID とスレッド ID はサーバー全体で一意にするので、採番を1か所で持てるほうが単純なため。量は1ユーザーのレビューの分なので、まとめても重くならない
- サーバーは読み込んだ内容をメモリーに持ち、書き込みのときだけファイルに書く
- 作業ツリーの外に置くことで、Claude Code が作業中にたまたまステータスを読むことを避ける
- 書き込むのはサーバーだけ。一時ファイルに書いてから置き換えることで、途中でクラッシュしてもファイルが壊れないようにする
- 作業ツリー単位だった以前の形式（`instances\`）は引き継がない。サーバーは読まず、`install.ps1` が削除する

### PR

```
Pull       { id, repositoryKey, title, body, base, head, state (active | archived), createdAt, updatedAt,
             stateChanges[], headRecords[], rangeSelection }
StateChange { state, changedBy (human | agent), changedAt, deliveredToAgent }
HeadRecord  { sha, mergeBase, recordedAt }
```

- `base` と `head` はブランチ名で持つ。PR はブランチを追いかけるので、Claude Code がコミットを足せば差分も進む
- `stateChanges` は状態の変化の履歴。ユーザーによる変化のうち `deliveredToAgent` が立っていないものを `lr wait` で配信する
- `updatedAt` は Title、Description、Base の書き換え、Head の記録の追加、スレッドへの書き込みで更新する。一覧の並び順に使う

### ステータス

```
ReviewMark { path, contentId, status, updatedAt }
```

- ステータスは PR ごとに、「パスと内容の組」に付ける。`contentId` は変更後の内容の ID
  - 通常は git の blob の SHA（`git hash-object` と同じ値）。コミット同士の比較では `git diff --raw` の値、作業ツリーとの比較では `git hash-object --stdin-paths` で算出する
  - 削除は `deleted:` + 削除前の blob の SHA、submodule は `commit:` + コミットの SHA
- 表示のたびに、パスと現在の `contentId` が一致する記録を探す。なければ `Unreviewed`。内容が変わると自動で `Unreviewed` になる
- 範囲を切り替えて以前の内容に戻れば、そのときのステータスも戻る。変更前を変えただけでは変更後の中身は変わらないのでステータスは変わらない
- `Unreviewed` に戻すと記録を消す。1つのパスにつき記録は新しい順に20件まで残す
- UI 向けのエンドポイント（`/api/ui/*`）だけで扱い、Claude 向けのエンドポイント（`/api/agent/*`）には出さない

### スレッド

```
Thread  { id, pullId, path, side, startLine, endLine, codeSnapshot, resolved, reopenPending, createdAt, messages[] }
Message { id, author (human | agent), body, createdAt, deliveredToAgent }
```

- `codeSnapshot` はコメントした時点の対象コード。ファイルが変わっても会話の文脈が残る
- 現在の差分で、スレッドの列の `startLine`〜`endLine` の行が `codeSnapshot` と一致しなければ outdated とする。今の範囲にファイルがない場合も outdated。ファイル全体の内容ではなく対象行だけを比べるので、離れた場所の変更では outdated にならない
  - `codeSnapshot` と同じ並びの行が現在のファイルにちょうど1か所あれば、その位置に付け直して表示する（行の追加・削除でずれた場合）。スレッドには「移動: 元 n 行目」と添え、Claude には今の位置を `range` で渡し `outdated: false` とする
  - 見つからなければ、ファイルヘッダーの下に「古いコードへのコメント」としてまとめて表示する
- 「Claude の返事待ち」の判定は「未解決で、最後のメッセージが `human`」
- Claude に渡すときの outdated の判定は、PR のデフォルトの範囲（分岐点 → 最新）で行う。UI で選んでいる範囲には左右されない

## 7. サーバー

### API

UI 向けと Claude 向けでエンドポイントを分ける。Claude 向けのエンドポイントにはステータスを返す API を作らない。

| エンドポイント | 用途 |
|---|---|
| `GET /api/ui/pulls?state` | PR 一覧（リポジトリごと） |
| `GET /api/ui/pulls/{id}` | PR の詳細（Title、Description、Base、Head、状態、リポジトリ） |
| `POST /api/ui/pulls/{id}/archive` / `unarchive` | アーカイブ / 戻す |
| `GET /api/ui/pulls/{id}/range` | 範囲（Base、merge-base、コミット列、以前の Head、選択、差分を取る SHA） |
| `PUT /api/ui/pulls/{id}/range` | 範囲を変更して保存 |
| `POST /api/ui/pulls/{id}/range/reset` | 範囲をデフォルトに戻す |
| `GET /api/ui/pulls/{id}/changes` | 現在の範囲のファイル一覧（変更種別、追加・削除行数、ステータス、スレッド数） |
| `GET /api/ui/pulls/{id}/file?path` | 現在の範囲の1ファイル分のサイドバイサイド差分。一覧にないパスは拒否する |
| `PUT /api/ui/pulls/{id}/status` | ステータスを変更 |
| `POST /api/ui/pulls/{id}/threads` | スレッドを作成 |
| `POST /api/ui/threads/{id}/messages` | ユーザーの返信 |
| `POST /api/ui/threads/{id}/resolve` / `reopen` | 解決 / 再開 |
| `GET /api/ui/events?pull` | SSE。PR の更新、スレッドの更新、Claude の待機状態、差分の変化。`pull` を指定すると、その PR の差分の監視を張る |
| `POST /api/ui/shutdown` | UI の「終了」ボタン用 |
| `GET /api/agent/status?repo` | `lr status` 用 |
| `POST /api/agent/pulls` | `lr pr create` 用 |
| `PATCH /api/agent/pulls/{id}` | `lr pr edit` 用 |
| `GET /api/agent/pulls?repo&state` | `lr pr list` 用 |
| `GET /api/agent/pulls/{id}` | `lr pr show` 用 |
| `POST /api/agent/pulls/{id}/unarchive` | `lr pr unarchive` 用 |
| `GET /api/agent/threads?repo&pull&open` | `lr threads` 用 |
| `GET /api/agent/wait?repo` | `lr wait` 用の long-poll。`repo` は複数指定できる |
| `POST /api/agent/threads/{id}/reply` | `lr reply` 用。レスポンスに `lr wait` の待機有無を含める |
| `POST /api/agent/shutdown` | `lr stop` 用 |

- アーカイブ済みの PR への変更（スレッドの作成、返信、解決、ステータス、`PATCH`）は拒否する
- `repo` には lr コマンドがカレントフォルダーから求めたパスを渡す。サーバーはそのパスで `git rev-parse --git-common-dir` を実行し直し、リポジトリを特定する

### localhost の保護

- `127.0.0.1` のランダムなポートだけでリッスンする
- 起動時にランダムなトークンを発行し、`instance.json` に書く
  - `lr` コマンドは `Authorization` ヘッダーで送る
  - ブラウザは最初に `/?token=...` で開き、サーバーがトークンを Cookie（`HttpOnly`、`SameSite=Strict`）に移す
- `Host` ヘッダーが `127.0.0.1:<port>` 以外のリクエストは拒否する。DNS リバインディング対策
- 更新系のリクエストは `Origin` ヘッダーも確認する

### 1インスタンスの保証

- サーバーはロックファイル `server.lock` を共有なしで開いてからリッスンを始める。開けなければ終了コード 0 で終了する。ロックはプロセスが終われば OS が自動で解放する（名前付き Mutex はスレッドに結びつき、非同期処理と相性が悪いためファイルにした）
- `lr open` の手順
  1. `instance.json` を読み、`/api/agent/status` に問い合わせる
  2. レスポンスがあれば、その URL をブラウザで開いて終了する
  3. レスポンスがなければ `lr serve` を ShellExecute（非表示ウィンドウ）で起動し、`instance.json` が更新されてレスポンスが返るまで待ってからブラウザを開く。ShellExecute は標準入出力のハンドルを引き継がないので、Claude Code の Bash はサーバーの終了を待たずに戻れる
  4. サーバーが 0 以外の終了コードでクラッシュしたら、待たずに失敗を報告する。原因は `server.log` に書かれる
- 2つの `lr open` が同時に走っても、ロックを取れるのは1つだけ。もう一方のサーバーはすぐ終了し、`lr open` は勝った側に接続する
- `lr pr` の各コマンドも、サーバーが止まっていれば `lr open` と同じ手順で起動する（ブラウザは開かない）。Claude Code が起票や確認のたびにブラウザを開かずに済むようにするため

### サーバーの終了

| トリガー | 動作 |
|---|---|
| `lr stop` | すぐに終了する |
| UI の「終了」ボタン | すぐに終了する。UI には「停止しました。`lr open` で再開できます」と出す |
| 接続がない状態が30分続く | ブラウザ（SSE）と `lr wait` のどちらも接続していない時間を数え、30分に達したら終了する。どちらかが再接続したらカウントをリセットする |
| Windows のログオフ・シャットダウン | OS に終了させられる。状態は変更のたびに保存済みなので失われない |

- 終了時は `instance.json` を削除する。ロックファイルは OS が解放する
- 30分待つのは、タブを閉じてすぐ開き直す場合や、Claude Code を再起動する場合にサーバーを使い続けるため。起動が速く状態も保存されているので、終了してしまっても `lr open` ですぐ戻れる
- ブラウザの UI はサーバーとの接続が切れたら「サーバーに接続できません。`lr open` で再開できます」と出す。スリープから復帰したときにサーバーが終了していた場合もこの表示になる

### git の呼び出し

- リポジトリの共通フォルダーは `git rev-parse --path-format=absolute --git-common-dir` で算出する。上位フォルダーへの探索は自前で書かず、git に任せる。git は他のユーザーが所有するリポジトリを拒否する（`safe.directory`）ので、その保護をそのまま受けられる
- git リポジトリの外で実行した場合は、その旨を出して終了コード 2 で終わる
- submodule の中で実行した場合は、submodule 自身がリポジトリになる
- Head をどこでもチェックアウトしていないときは、コミット同士の操作（merge-base、コミット列、コミット同士の差分）を共通フォルダーで `git -C <共通フォルダー> ...` の形で呼ぶ。git は共通フォルダーの中で実行されるとそこをリポジトリとして扱うので、作業ツリーがなくても動く
- Head をチェックアウトしている作業ツリーは `git worktree list --porcelain` で求める。作業中の変更を含む操作は `git -C <その作業ツリーのルート> ...` で呼ぶ
- どちらも `-c core.quotepath=false -c core.longpaths=true -c core.fsmonitor=false` を付ける
  - `core.quotepath=false`：日本語などのファイル名をエスケープせずにそのまま出す。改行や `"` を含むパスは引き続きエスケープされるので、パーサーで元に戻す
  - `core.longpaths=true`：260文字を超えるパスを扱えるようにする（Git for Windows の設定）。`core.fsmonitor` はリポジトリの設定から任意のプログラムを起動できるため、このツールからは無効にする
- 差分は `--no-color --no-ext-diff --no-textconv` を付ける。リポジトリの設定による外部プログラムの実行と、表示の加工を避ける
- 差分の解析（ユニファイド形式のパース）は自前で書く

## 8. Claude Code との連携

### Skill

リポジトリの `claude/skills/local-review/SKILL.md` に置き、`scripts/install.ps1` が `~/.claude/skills/` にコピーする（第10節「配布」）。主な内容は次のとおり。

- 「レビューしよう」「PR 出して」などで起動する
- 第3節の手順 2 の順に実行する
- コードを直したら、Description が実態とずれていないか見直し、ずれていれば `lr pr edit` で直す
- `lr wait` は Bash のバックグラウンド実行で起動する。add-dir で複数のリポジトリを扱っているときは、PR を起票したリポジトリをカンマで区切ってすべて `--repo` に渡す。終了したら出力を読んで返信し、もう一度起動する
- `lr wait` が終了コード 2 で終わったら `lr open` を実行してからやり直す
- `pull.archived` を受け取ったら、その PR は閉じたものとして扱い、そのスレッドには返信しない。待ち受けているリポジトリにアクティブな PR が残っていなければ、`lr wait` を再起動しない
- アーカイブ済みの PR のブランチで作業を再開するときは、新しく起票せず `lr pr unarchive` で戻す
- ターミナルでスレッドについて話した結論も、`lr reply` で同じスレッドに書く
- `%LOCALAPPDATA%\LocalReview` の中は読まない

### lr wait の再起動漏れ対策

| 仕組み | 動作 |
|---|---|
| UI の表示 | `lr wait` が接続していないと「Claude 未接続」と出る |
| `lr reply` の出力 | 待機中の `lr wait` がなければ、再起動を促す1行を出す |
| イベントは失われない | 次の `lr wait` が未配信の分をすぐに返す |
| Stop hook（必要になったら） | Claude Code がターンを終える前に `lr status` を確認し、未待機なら終了を止める |

## 9. 依存

| 対象 | 依存 |
|---|---|
| 実行ファイルに含まれるもの | .NET 10 と ASP.NET Core 共有フレームワーク、`Microsoft.Extensions.DependencyInjection.Abstractions` のみ |
| ビルド時だけ使うもの | ConsoleAppFramework（ソースジェネレーター。コマンド解析とヘルプを任せる。企業が管理し、更新も続いている） |
| 開発時だけ使うもの | `xunit.v3`（テスト） |
| 実行時に必要なもの | `git`（インストール済みのもの） |
| UI | highlight.js（シンタックスハイライト）と、その Razor 定義 highlightjs-cshtml-razor。実行ファイルに埋め込み、CDN は使わない |

## 10. プロジェクト構成

csharp-project-scaffold の `cli` 種別を土台にする。TFM は `net10.0`。

```
src/LocalReview.Cli/                    lr.exe。コマンド解析、HTTP サーバー、UI ファイル（埋め込み）
src/LocalReview.Applications/           ユースケースと、Infrastructure へのインターフェース
src/LocalReview.Models/                 PR、範囲、差分、ステータス、スレッドの型とルール
src/LocalReview.Infrastructure.Git/     git コマンドの呼び出し、差分の解析
src/LocalReview.Infrastructure.IO/      ステートファイルの読み書き、インスタンス管理（ロックファイル、instance.json）
tests/LocalReview.Models.Tests/
tests/LocalReview.Applications.Tests/
tests/LocalReview.Infrastructure.Git.Tests/   差分パーサーのテスト
claude/skills/local-review/             Claude Code のスキル
scripts/install.ps1                     ソースからのインストールと更新
```

### scaffold 規約から外す点

| 規約 | この設計 | 理由 |
|---|---|---|
| Cli に `Microsoft.Extensions.Hosting` を入れる | 入れない | ASP.NET Core 共有フレームワークに Generic Host が含まれる |
| Cli は `Microsoft.NET.Sdk` | `Microsoft.NET.Sdk.Web` | HTTP サーバーを同じ実行ファイルに持つため |

`LocalReview.Cli` は `<AssemblyName>lr</AssemblyName>`、`<PublishAot>true</PublishAot>` とし、`WebApplication.CreateSlimBuilder` と System.Text.Json のソース生成を使う。

### 配布

リポジトリを clone し、ソースからインストールする。git と .NET 10 SDK が要る。

1. リポジトリを `git clone` する
2. `scripts/install.ps1` を実行する。checkout しているソースを `dotnet publish` でインストール先（既定は `%LOCALAPPDATA%\Programs\LocalReview`、`-InstallDirectory` で変えられる）に発行し、ユーザーの PATH に追加する。同じソースのスキルを `~/.claude/skills/local-review` にコピーする
3. 更新は `git pull` してから `install.ps1` を再実行する

- 発行はフレームワーク依存にする（`-p:PublishAot=false`）。Native AOT は MSVC のリンカー（Visual Studio の「C++ によるデスクトップ開発」）を求めるため。インストールに .NET SDK を使うので、ランタイムなしで動く利点は効かない
- lr.exe とスキルは同じコミットから入るので、バージョンがずれない
- 起動中の lr.exe は上書きできないので、`install.ps1` は起動中なら `lr stop` を促して止まる
- lr はローカル（127.0.0.1）でしかリッスンしないので、配布の経路に検証の仕組みは足さない。ConsoleAppFramework は `[5.8.1]` でバージョンを固定し、上げるときに判断する
- UI に含めたライブラリはコードを読んでから、バージョンを固定して `wwwroot/vendor/` に置く。脆弱性が見つかれば更新する。ライセンス表示は `THIRD-PARTY-NOTICES.md` にまとめ、インストール先にも置く
- Native AOT の発行は、C++ のビルドツールがあれば手で実行できる（`dotnet publish src/LocalReview.Cli -c Release -r win-x64`）。PATH の通った `vswhere.exe` も要る

## 11. 実装の順番

段階 1〜4 は作業ツリー単位の設計で実装済み。段階 5 から PR 方式に移す。

| 段階 | 内容 | 完了条件 |
|---|---|---|
| 1 | ソリューション作成、インスタンス管理、`lr open` / `lr stop`、差分一覧と表示、範囲セレクター | 完了 |
| 2 | ステータスと、変更時の `Unreviewed` への戻し | 完了 |
| 3 | スレッドの UI、Claude 向け API、`lr threads` / `lr wait` / `lr reply`、Skill | 完了 |
| 4 | outdated の表示、前後行の展開 | 完了 |
| 5 | ユーザー単位のサーバーと保存先、PR のデータ、`lr pr create` / `edit` / `list` / `show`、PR 一覧、PR 詳細（概要タブと、既存の差分表示をファイルタブに移したもの）、スレッドとステータスを PR 単位に移す、範囲セレクターを Head のコミット列で選ぶ形にする | 完了 |
| 6 | `lr wait` のリポジトリ指定、アーカイブと戻す（`lr pr unarchive`）、`pull.*` イベント、アーカイブ済みの PR の読み取り専用表示、Skill の更新 | 完了 |
| 7 | Head の記録と以前の Head | 完了 |

### 試作で検証すること

| 確認事項 | 結果 / 検証できなかったときの代替案 |
|---|---|
| Claude Code のバックグラウンド実行で `lr wait` が期限なしで待てる | 確認済み（段階 3、短時間）。Bash のバックグラウンド実行で待機し、コメントが来ると出力して終了、Claude Code に通知が届いた。長時間（数十分以上）の待機は実運用で検証する。だめなら `lr wait --timeout` を追加する |
| Claude Code の Bash から起動したサーバーが、コマンド終了後も生き残る | 確認済み（段階 1）。ShellExecute での起動で、Bash はすぐ戻り、サーバーは残る |
| Native AOT で minimal API と埋め込みファイル配信が動く | 確認済み（段階 1）。`lr.exe` 約15MB、`lr open` からサーバーレスポンスまで約0.26秒、メモリ約27MB |
| 共通フォルダーで git を実行して、作業ツリーなしにコミット同士の差分とコミット列を取れる | 確認済み（段階 5）。`git -C <共通フォルダー>` で `log`、`diff`、`merge-base`、`worktree list` が動いた |

### 開発メモ

- AOT 版の発行には Visual Studio の C++ ビルドツールが必要。Git Bash から発行すると `vswhere.exe` が見つからないので、PowerShell か Developer PowerShell から実行する
- `bin\Debug` の `lr.exe` でサーバーを起動したままだとビルドで上書きできない。`lr stop` してからビルドする
- Windows の git は1回起動するのに約50ms かかる。速さは git の呼び出し回数でほぼ決まるので、次のようにして減らしている
  - 互いに依存しない呼び出しは並列にする（HEAD とデフォルトブランチ、`diff --raw` と `diff --numstat` と `ls-files` など）
  - merge-base とコミット列は「Head のコミット＋Base の先頭のコミット」の組ごとにキャッシュする。コミットは書き換わらないので組が同じなら結果も同じ
  - ファイルを開くときは、10秒以内に取得した変更の一覧を再利用する（差分そのものは毎回 git から取得する）
  - 目安（Debug ビルド、サンプルリポジトリ）：ファイルを開く 0.03秒、一覧 0.12秒、ステータス変更 0.14秒

## 12. 課題（後で対応する）

| # | 課題 | 内容 |
|---|---|---|
| T2 | バイナリの変更を「差分あり」として示す | 差分の中身は表示しない。変更があることを一覧と差分ビューではっきり示す（今は一覧に「バイナリ」、差分ビューに「差分は表示しません」と出るだけ）。サイズの変化（例: 12KB → 15KB）を添えるかは実装時に決める |
| T4 | PR 全体へのコメント | 行に紐付かない、PR 全体や Description へのコメント（Azure DevOps の「概要」タブのコメント）を作るか。作るなら `lr wait` で Claude Code に届けるイベントが増える |
| T5 | 以前の Head を gc から守るか | 今は reflog に任せ、gc されたら選べなくする。守るなら `refs/local-review/` のような独自の ref をリポジトリに作ることになるが、ユーザーのリポジトリに書き込むことになる |

T3（Base と Compare が同じブランチのときの範囲）は、PR 方式で Head を明示するようにしたので解消した。
