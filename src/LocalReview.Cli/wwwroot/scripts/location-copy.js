// 選んでいる場所（ファイルのパスと行）を、AI などに渡せる文字にしてクリップボードにコピーする（Ctrl+Shift+C）。
//
// 文字の形:
// - コードを選んでいれば、1行目に「パス:開始行-終了行」（1行だけなら「パス:行」）、続けて選んだ行のコードをコードブロックで付ける
//   作業ツリーのファイルがレビューしている範囲から変わっていても、コードで照合できるようにするため
// - 変更前の側を選んだときは、場所の1行を「git show 短縮SHA:パス  # 開始行-終了行 行目」にする（パスは変更前のもの）
//   今のファイルにはない行なので、どのコミットのファイルかが分からないと辿れない。git の正規のコマンドの形なら、文脈がなくてもそのまま実行して辿れる
// - 何も選んでいなければ、パスだけ

import { showError, showInfo } from "./notifications.js";
import { registerShortcut } from "./shortcuts.js";

/**
 * 場所の1行（変更後なら「パス:行」、変更前なら「git show 短縮SHA:パス  # 行 行目」）を作る。
 * @param {{ path: string, beforeSha: string | null, lines: { number: number }[] }} location 選んでいる場所。
 * @returns {string} 場所の1行。
 */
function formatPlace({ path, beforeSha, lines }) {
  if (lines.length === 0) { return path; }
  const numbers = lines.map((line) => line.number);
  const first = Math.min(...numbers);
  const last = Math.max(...numbers);
  const range = first === last ? `${first}` : `${first}-${last}`;
  return beforeSha ? `git show ${beforeSha}:${path}  # ${range} 行目` : `${path}:${range}`;
}

/**
 * コピーする文字を作る。コードブロックの囲みは、コードの中のバッククォートの並びより長くする。
 * @param {{ path: string, beforeSha: string | null, lines: { number: number, text: string }[] }} location 選んでいる場所。
 * @returns {string} コピーする文字。
 */
export function formatLocation(location) {
  const place = formatPlace(location);
  if (location.lines.length === 0) { return place; }
  const code = location.lines.map((line) => line.text).join("\n");
  const longestRun = Math.max(0, ...(code.match(/`+/g) ?? []).map((run) => run.length));
  const fence = "`".repeat(Math.max(3, longestRun + 1));
  return `${place}\n${fence}\n${code}\n${fence}\n`;
}

/**
 * Ctrl+Shift+C で、選んでいる場所をコピーするようにする。
 * @param {() => ({ path: string, beforeSha: string | null, lines: { number: number, text: string }[] } | null)} locate 選んでいる場所を返す。ファイルを表示していなければ null。
 * @returns {string} ショートカットの表示用の名前。
 */
export function registerLocationCopy(locate) {
  return registerShortcut({
    key: "c",
    ctrl: true,
    shift: true,
    run: async () => {
      const location = locate();
      if (!location) {
        showError("ファイルを表示していないため、コピーできません。");
        return;
      }
      try {
        await navigator.clipboard.writeText(formatLocation(location));
        showInfo(`コピーしました：${formatPlace(location)}`);
      } catch (error) {
        showError(`コピーできませんでした：${error instanceof Error ? error.message : String(error)}`);
      }
    },
  });
}
