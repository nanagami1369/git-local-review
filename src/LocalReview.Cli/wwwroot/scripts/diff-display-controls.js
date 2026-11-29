// ツールバーの、差分の表示のセレクター（左右 / 変更後 / プレビュー）と「省略」ボタン。

import { registerShortcut } from "./shortcuts.js";

/** 今のファイルを描けない表示のツールチップ。対応する形式は増えるので、形式の名前は出さない。 */
const UNAVAILABLE_TITLE = "このファイルはプレビューできません";

/**
 * 表示のセレクターと省略のボタンを作る。表示が選ばれたら onModeChange(name)、省略が押されたら（Ctrl+M でも）onFoldToggle() を呼ぶ。
 */
export function createDiffDisplayControls({ onModeChange, onFoldToggle }) {
  const options = [...document.querySelectorAll(".view-mode-option")];
  const foldToggle = document.getElementById("fold-toggle");

  for (const option of options) {
    option.dataset.availableTitle = option.title;
    option.addEventListener("click", () => onModeChange(option.dataset.mode));
  }
  foldToggle.addEventListener("click", onFoldToggle);
  const foldShortcut = registerShortcut({ key: "m", ctrl: true, run: onFoldToggle });
  foldToggle.title = `変更のない行を省略する（${foldShortcut}）`;

  return {
    /**
     * 描いている表示、表示を描けるか、省略の On / Off、省略が効くかを反映する。
     * 選ばれて見えるのは描いている表示。今のファイルを描けない表示は押せなくする。省略が効かない表示では、省略のボタンを押せなくする。
     */
    render({ shownModeName, canShow, isFolding, canFold }) {
      for (const option of options) {
        const available = canShow(option.dataset.mode);
        option.setAttribute("aria-checked", String(option.dataset.mode === shownModeName));
        option.disabled = !available;
        option.title = available ? option.dataset.availableTitle : UNAVAILABLE_TITLE;
      }
      foldToggle.setAttribute("aria-pressed", String(isFolding));
      foldToggle.disabled = !canFold;
    },
  };
}
