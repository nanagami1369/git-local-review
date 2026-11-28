// 画面の下と右上に出す通知（全画面共通）。

const connectionNotice = document.getElementById("connection-notice");
const errorToast = document.getElementById("error-toast");

/** エラーを出してから消すまでの時間（ミリ秒）。 */
const ERROR_DURATION = 6000;

let errorTimer = 0;

/** エラーを右上に一定時間だけ出す。 */
export function showError(error) {
  errorToast.textContent = error instanceof Error ? error.message : String(error);
  errorToast.hidden = false;
  clearTimeout(errorTimer);
  errorTimer = setTimeout(() => { errorToast.hidden = true; }, ERROR_DURATION);
}

/** サーバーとの接続の状態を画面の下に出す。空文字なら消す。 */
export function showNotice(text) {
  connectionNotice.textContent = text;
  connectionNotice.hidden = !text;
}
