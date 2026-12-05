// 右上の、Claude（lr wait）が待機しているかの表示（全画面共通）。

const element = document.getElementById("agent-state");

/** 待機しているかを表示に反映する。 */
export function renderAgentState(isWaiting) {
  element.classList.toggle("is-waiting", isWaiting);
  element.textContent = isWaiting ? "● Claude 待機中" : "○ Claude 未接続";
  element.title = isWaiting
    ? "lr wait が待機しています。PR の状態を変えると、すぐ Claude に届きます。"
    : "lr wait が待機していません。PR の状態の変化は保存され、次に lr wait を起動したときに届きます。";
}
