// 上部のバーの「設定」と、その中の項目（全画面共通）。設定はサーバー全体のもの。

import { api } from "./api.js";
import { showError } from "./notifications.js";
import { createPopover } from "./popover.js";

/**
 * 設定のポップオーバーを作り、サーバーから設定を読み込む。
 * 設定が分かったとき（最初、自分で変えたとき、ほかの画面で変わったとき）に onChange(settings) を呼ぶ。
 * 戻り値の apply(settings) は、SSE で届いた設定を反映する。
 */
export function createSettingsPanel({ onChange }) {
  const trigger = document.getElementById("settings-trigger");
  const popover = document.getElementById("settings-popover");
  const useRemotePulls = document.getElementById("use-remote-pulls");

  const apply = (settings) => {
    useRemotePulls.checked = settings.useRemotePulls;
    onChange(settings);
  };

  createPopover(trigger, popover, () => useRemotePulls.focus());
  useRemotePulls.addEventListener("change", async () => {
    useRemotePulls.disabled = true;
    try {
      apply(await api("/api/ui/settings", { method: "PUT", body: JSON.stringify({ useRemotePulls: useRemotePulls.checked }) }));
    } catch (error) {
      useRemotePulls.checked = !useRemotePulls.checked;
      showError(error);
    } finally {
      useRemotePulls.disabled = false;
    }
  });

  const load = async () => {
    try {
      apply(await api("/api/ui/settings"));
    } catch (error) {
      showError(error);
    }
  };
  load();
  return { apply, reload: load };
}
