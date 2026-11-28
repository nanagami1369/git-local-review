// キーボードのショートカットを1か所で受ける。登録したキーの組み合わせが重なったら、登録の時点でエラーにする。

/** 登録済みのショートカット。 */
const bindings = [];

/** 修飾キーとキーの組み合わせを、比べられる文字列にする。 */
function comboOf({ key, ctrl = false, shift = false, alt = false }) {
  return `${ctrl ? "Ctrl+" : ""}${shift ? "Shift+" : ""}${alt ? "Alt+" : ""}${key.toUpperCase()}`;
}

/**
 * ショートカットを登録し、表示用の名前（「Ctrl+M」など）を返す。
 * key は KeyboardEvent.key の値（大文字・小文字は区別しない）。run は押されたときに呼ぶ処理。
 */
export function registerShortcut({ key, ctrl = false, shift = false, alt = false, run }) {
  const combo = comboOf({ key, ctrl, shift, alt });
  if (bindings.some((binding) => binding.combo === combo)) {
    throw new Error(`ショートカット ${combo} はすでに登録されています。`);
  }
  bindings.push({ combo, run });
  return combo;
}

document.addEventListener("keydown", (event) => {
  if (event.metaKey) { return; }
  // 文字を入力している場所では、入力を優先する。
  if (event.target.closest?.("input, textarea, select, [contenteditable]")) { return; }
  const combo = comboOf({ key: event.key, ctrl: event.ctrlKey, shift: event.shiftKey, alt: event.altKey });
  const binding = bindings.find((item) => item.combo === combo);
  if (!binding) { return; }
  event.preventDefault();
  binding.run();
});
