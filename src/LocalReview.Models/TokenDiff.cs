namespace LocalReview.Models;

/// <summary>
/// 2つの列の最長共通部分列を、Myers の差分（線形の記憶域で中央の蛇を探す版）で求める。
/// 時間は「列の長さの合計 × 違いの量」に比例するので、似ている列どうしなら長くても速い。
/// </summary>
public static class TokenDiff {
    /// <summary>
    /// 2つの列で、共通する要素の位置の組を求める。組は両方の位置について昇順に並ぶ。
    /// </summary>
    /// <param name="oldItems">変更前の列。</param>
    /// <param name="newItems">変更後の列。</param>
    /// <param name="maxWork">計算の手間（探索で調べる位置の数）の上限。</param>
    /// <returns>共通する要素の位置の組。手間が上限を超えたら <see langword="null"/>。</returns>
    public static IReadOnlyList<(int Old, int New)>? Match(IReadOnlyList<int> oldItems, IReadOnlyList<int> newItems, long maxWork) {
        var search = new Search([.. oldItems], [.. newItems], maxWork);
        var matches = new List<(int, int)>();
        return search.Compare(0, oldItems.Count, 0, newItems.Count, matches) ? matches : null;
    }

    /// <summary>1回の比較の状態。探索の作業領域と、残りの手間を持つ。列は配列で持つ（内側の繰り返しで要素を何度も読むため）。</summary>
    /// <param name="oldItems">変更前の列。</param>
    /// <param name="newItems">変更後の列。</param>
    /// <param name="maxWork">計算の手間の上限。</param>
    private sealed class Search(int[] oldItems, int[] newItems, long maxWork) {
        /// <summary>変更前の列。</summary>
        private readonly int[] _old = oldItems;

        /// <summary>変更後の列。</summary>
        private readonly int[] _new = newItems;

        /// <summary>前から探すときの、対角線ごとに届いた変更前の位置。添字は対角線の番号に <see cref="_offset"/> を足したもの。</summary>
        private readonly int[] _forward = new int[(oldItems.Length + newItems.Length) * 2 + 4];

        /// <summary>後ろから探すときの、対角線ごとに届いた位置（末尾から数えた距離）。</summary>
        private readonly int[] _backward = new int[(oldItems.Length + newItems.Length) * 2 + 4];

        /// <summary>対角線の番号を配列の添字にするために足す値。</summary>
        private readonly int _offset = oldItems.Length + newItems.Length + 2;

        /// <summary>残りの計算の手間。</summary>
        private long _remainingWork = maxWork;

        /// <summary>範囲どうしを比べ、共通する要素の位置の組を順に足す。</summary>
        /// <param name="oldStart">変更前の範囲の始まり。</param>
        /// <param name="oldEnd">変更前の範囲の終わり（含まない）。</param>
        /// <param name="newStart">変更後の範囲の始まり。</param>
        /// <param name="newEnd">変更後の範囲の終わり（含まない）。</param>
        /// <param name="matches">共通する要素の位置の組を足す先。</param>
        /// <returns>手間が上限に収まったら <see langword="true"/>。</returns>
        public bool Compare(int oldStart, int oldEnd, int newStart, int newEnd, List<(int, int)> matches) {
            while (oldStart < oldEnd && newStart < newEnd && _old[oldStart] == _new[newStart]) {
                matches.Add((oldStart++, newStart++));
            }
            var suffix = 0;
            while (oldStart < oldEnd && newStart < newEnd && _old[oldEnd - 1] == _new[newEnd - 1]) {
                oldEnd--;
                newEnd--;
                suffix++;
            }
            if (oldStart < oldEnd && newStart < newEnd) {
                var snake = FindMiddleSnake(oldStart, oldEnd, newStart, newEnd);
                if (snake is not { } found) {
                    return false;
                }
                if (!Compare(oldStart, found.OldStart, newStart, found.NewStart, matches)) {
                    return false;
                }
                for (var i = 0; i < found.OldEnd - found.OldStart; i++) {
                    matches.Add((found.OldStart + i, found.NewStart + i));
                }
                if (!Compare(found.OldEnd, oldEnd, found.NewEnd, newEnd, matches)) {
                    return false;
                }
            }
            for (var i = 0; i < suffix; i++) {
                matches.Add((oldEnd + i, newEnd + i));
            }
            return true;
        }

        /// <summary>
        /// 最短の編集の道の、真ん中にある蛇（共通する要素が続く区間）を、前と後ろから同時に探して求める。
        /// 範囲の先頭と末尾は、呼び出し元で共通する要素を除いてある。
        /// </summary>
        /// <param name="oldStart">変更前の範囲の始まり。</param>
        /// <param name="oldEnd">変更前の範囲の終わり（含まない）。</param>
        /// <param name="newStart">変更後の範囲の始まり。</param>
        /// <param name="newEnd">変更後の範囲の終わり（含まない）。</param>
        /// <returns>蛇の始まりと終わりの位置（列全体での位置）。手間が上限を超えたら <see langword="null"/>。</returns>
        private (int OldStart, int NewStart, int OldEnd, int NewEnd)? FindMiddleSnake(int oldStart, int oldEnd, int newStart, int newEnd) {
            var oldLength = oldEnd - oldStart;
            var newLength = newEnd - newStart;
            var delta = oldLength - newLength;
            var isOdd = (delta & 1) != 0;
            var maxDistance = (oldLength + newLength + 1) / 2;
            _forward[_offset + 1] = 0;
            _backward[_offset + 1] = 0;
            for (var distance = 0; distance <= maxDistance; distance++) {
                _remainingWork -= distance + 1;
                if (_remainingWork < 0) {
                    return null;
                }
                // 前から探す。対角線 k は「変更前の位置 − 変更後の位置」。
                for (var k = -distance; k <= distance; k += 2) {
                    var x = k == -distance || (k != distance && _forward[_offset + k - 1] < _forward[_offset + k + 1])
                        ? _forward[_offset + k + 1]
                        : _forward[_offset + k - 1] + 1;
                    var y = x - k;
                    var (startX, startY) = (x, y);
                    while (x < oldLength && y < newLength && _old[oldStart + x] == _new[newStart + y]) {
                        x++;
                        y++;
                    }
                    _remainingWork -= x - startX;
                    _forward[_offset + k] = x;
                    // 後ろからの探索の対角線は delta − k。一つ前の距離まで探した範囲に入っていて、重なっていれば、ここが真ん中。
                    var backwardK = delta - k;
                    if (isOdd && backwardK >= -(distance - 1) && backwardK <= distance - 1 && x + _backward[_offset + backwardK] >= oldLength) {
                        return (oldStart + startX, newStart + startY, oldStart + x, newStart + y);
                    }
                }
                // 後ろから探す。位置は末尾から数えた距離で持つ。
                for (var k = -distance; k <= distance; k += 2) {
                    var x = k == -distance || (k != distance && _backward[_offset + k - 1] < _backward[_offset + k + 1])
                        ? _backward[_offset + k + 1]
                        : _backward[_offset + k - 1] + 1;
                    var y = x - k;
                    var (startX, startY) = (x, y);
                    while (x < oldLength && y < newLength && _old[oldEnd - 1 - x] == _new[newEnd - 1 - y]) {
                        x++;
                        y++;
                    }
                    _remainingWork -= x - startX;
                    _backward[_offset + k] = x;
                    var forwardK = delta - k;
                    if (!isOdd && forwardK >= -distance && forwardK <= distance && x + _forward[_offset + forwardK] >= oldLength) {
                        return (oldEnd - x, newEnd - y, oldEnd - startX, newEnd - startY);
                    }
                }
            }
            return null;
        }
    }
}
