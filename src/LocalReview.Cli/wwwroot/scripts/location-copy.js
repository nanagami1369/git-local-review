// 選んでいる場所（ファイルのパスと行）を、AI などに渡せる文字にしてクリップボードにコピーする（Ctrl+Shift+C）。
//
// 文字の形:
// - コードを選んでいれば、1行目に「パス:開始行-終了行」（1行だけなら「パス:行」）、続けて選んだ行のコードをコードブロックで付ける
//   作業ツリーのファイルがレビューしている範囲から変わっていても、コードで照合できるようにするため
// - 変更前の側を選んだときは、パスは変更前のもので、行番号のあとに「（変更前）」を付ける。今のファイルにはない行のため
// - 何も選んでいなければ、パスだけ

import { showError, showInfo } from "./notifications.js";
import { registerShortcut } from "./shortcuts.js";

/**
 * 場所の1行（「パス:行」）を作る。
 * @param {{ path: string, isBefore: boolean, lines: { number: number }[] }} location 選んでいる場所。
 * @returns {string} 場所の1行。
 */
function formatPlace({ path, isBefore, lines }) {
  if (lines.length === 0) { return path; }
  const numbers = lines.map((line) => line.number);
  const first = Math.min(...numbers);
  const last = Math.max(...numbers);
  const range = first === last ? `${first}` : `${first}-${last}`;
  return `${path}:${range}${isBefore ? "（変更前）" : ""}`;
}

/**
 * コピーする文字を作る。コードブロックの囲みは、コードの中のバッククォートの並びより長くする。
 * @param {{ path: string, isBefore: boolean, lines: { number: number, text: string }[] }} location 選んでいる場所。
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
 * @param {() => ({ path: string, isBefore: boolean, lines: { number: number, text: string }[] } | null)} locate 選んでいる場所を返す。ファイルを表示していなければ null。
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
