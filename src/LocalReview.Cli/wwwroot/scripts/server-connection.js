// サーバーとの接続（全画面共通）。SSE でイベントを受け、右上の「終了」でサーバーを止める。

import { api } from "./api.js";
import { showError, showNotice } from "./notifications.js";

/**
 * サーバーに接続する。pullId を渡すと、その PR の差分の変化も受け取る。
 * - onAgent(repositoryKeys): lr wait が待ち受けているリポジトリが分かったとき（最初と、変わるたび）
 * - onReconnected(): 切れていた接続が戻ったとき（切れている間の変化を取り直す）
 * - onPull(data) / onChanges(data): PR の変化、差分の変化
 * - onSettings(settings): 設定が変わったとき（ほかの画面で変えたときも）
 * 戻り値の isStopped() は、画面からサーバーを終了したか。
 */
export function connectServer({ pullId, onAgent, onReconnected, onPull, onChanges, onSettings }) {
  let stopped = false;

  const loadSession = async () => {
    try {
      const session = await api("/api/ui/session");
      onAgent(session.waitingRepositories);
    } catch (error) {
      showError(error);
    }
  };

  const query = pullId ? `?pull=${encodeURIComponent(pullId)}` : "";
  const source = new EventSource(`/api/ui/events${query}`);
  let disconnected = false;
  source.addEventListener("open", () => {
    showNotice("");
    // 切れている間に変わった分を再取得する。
    if (disconnected) {
      disconnected = false;
      loadSession();
      onReconnected();
    }
  });
  source.addEventListener("error", () => {
    disconnected = true;
    if (!stopped) {
      showNotice("サーバーに接続できません。lr open で再開できます。");
    }
  });
  source.addEventListener("agent", (event) => onAgent(JSON.parse(event.data).waitingRepositories));
  source.addEventListener("pull", (event) => onPull?.(JSON.parse(event.data)));
  source.addEventListener("changes", (event) => onChanges?.(JSON.parse(event.data)));
  source.addEventListener("settings", (event) => onSettings?.(JSON.parse(event.data)));

  document.getElementById("server-stop").addEventListener("click", async () => {
    if (!confirm("サーバーを終了しますか？\nPR とステータスは保存されているので、lr open で再開できます。")) { return; }
    try {
      await api("/api/ui/shutdown", { method: "POST" });
      stopped = true;
      source.close();
      showNotice("サーバーを終了しました。lr open で再開できます。");
    } catch (error) {
      showError(error);
    }
  });

  loadSession();
  return { isStopped: () => stopped };
}
