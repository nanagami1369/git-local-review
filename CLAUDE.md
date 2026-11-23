# LocalReview

## プロジェクト構成の変更について

プロジェクトの追加・削除・参照の変更を行うときは、`csharp-project-scaffold` スキルを参照すること。ディレクトリ規約、レイヤー間の参照方向、命名規則がそこに定義されている。

## コーディング規約

### 中括弧

`if` / `for` / `foreach` / `while` には、本体が1文であっても必ず中括弧を書く。1行に収めた記述も許可する。

```csharp
// OK
if (value is null) { throw new ArgumentNullException(nameof(value)); }

// OK
if (value is null) {
    throw new ArgumentNullException(nameof(value));
}

// 誤り例
if (value is null) throw new ArgumentNullException(nameof(value));
```

### ブレーススタイル

K&R スタイル。開き括弧は同一行に置く。

```csharp
public sealed class UserService {
    public User FindUser(int userId) {
        if (userId <= 0) {
            throw new ArgumentOutOfRangeException(nameof(userId));
        }
        return _users.SingleOrDefault(user => user.Id == userId);
    }
}
```

### 名前空間

ファイルスコープ名前空間を使う。

```csharp
namespace LocalReview.Models;
```

### 文字列結合

文字列補間のみを使う。

```csharp
// OK
var message = $"User {userName} not found";

// 誤り例
var message = "User " + userName + " not found";
```

### 型宣言

`var` を優先する。

### 変数名

意味の通る完全な語で書く。

```csharp
// OK
var user = GetUser();
var itemCount = items.Count;

// 誤り例
var usr = GetUser();
var cnt = items.Count;
```

略称を許可するのは以下の2つのみ。

- `for` ループで**ループ変数が1つだけ**の場合の `i`。2つ以上ネストする場合は `rowIndex` / `columnIndex` のように意味のある名前を付ける。
- ラムダ式内部の仮引数。

### LINQ

`SingleOrDefault` を優先する。要素が1つであることが前提の箇所で `FirstOrDefault` を使うと、想定外の重複を握り潰してしまう。複数該当しうる場面で先頭を取りたい場合に `FirstOrDefault` を使う。

### ドキュメントコメント

`field` / `property` / `method` の**すべて**に付ける。`private` も対象。

- `summary` は必須
- 引数がある場合は `param` が必須
- 戻り値がある場合は `returns` が必須

```csharp
/// <summary>ユーザーの一覧を保持する。</summary>
private readonly List<User> _users;

/// <summary>指定した識別子に一致するユーザーを取得する。</summary>
/// <param name="userId">検索対象のユーザー識別子。</param>
/// <returns>一致するユーザー。存在しない場合は <see langword="null"/>。</returns>
public User? FindUser(int userId) {
    return _users.SingleOrDefault(user => user.Id == userId);
}
```

### アナライザー

以下は `error` 扱い。違反するとビルドが失敗する。

- CA1304: Specify CultureInfo
- CA1305: Specify IFormatProvider
- CA1307: Specify StringComparison for clarity
- CA1310: Specify StringComparison for correctness

文字列比較・変換を書くときは、最初からカルチャや `StringComparison` を明示する。

## テスト

- xunit v3
- テストに使うのは標準の `Assert` と手書きのテストダブルのみ
- `tests/` に置くのは純粋なロジックのテスト。Infrastructure 層であっても、純粋ロジックが含まれるならテスト対象になる
- DB接続やファイルIOそのものを叩くテストは E2E に置く
