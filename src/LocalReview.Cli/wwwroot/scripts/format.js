/** 日時を「2026/11/28 12:34」の形にする。 */
export function formatDate(value) {
  return new Date(value).toLocaleString("ja-JP", { dateStyle: "short", timeStyle: "short" });
}

/** CSS のトークン（:root のカスタムプロパティ）の px の値を数値で読む。 */
export function readPixelToken(name) {
  return Number.parseFloat(getComputedStyle(document.documentElement).getPropertyValue(name));
}
