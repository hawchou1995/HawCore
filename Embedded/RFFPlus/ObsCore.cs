using System;
using System.Globalization;
using System.Threading;

namespace RFFPlus
{
    /// <summary>
    /// 观察用的纯逻辑（<b>不引用任何 Unity / il2cpp 类型</b>），因此可以在托管测试里直接跑。
    /// 只做四件事：单调观察号、状态哨兵、数值格式化、按类配额。
    /// 不参与任何决策，也不缓存任何跨调用的业务含义。
    /// </summary>
    internal static class ObsCore
    {
        private static int _nextId;

        /// <summary>同一次原生调用的观察号（只在观察真正开启时才取，取号本身即递增）。</summary>
        internal static int NextId()
        {
            return Interlocked.Increment(ref _nextId);
        }

        /// <summary>
        /// 观察状态。三种初始形态必须能区分：
        ///   * <c>Armed=false, ReadFailed=false</c> ⇒ <b>未武装</b>（观察关闭 / Postfix 不该输出）；
        ///   * <c>Armed=true, ReadFailed=true</c> ⇒ 武装了但 <b>HP 读失败</b>（日志写 <c>readfail</c>）；
        ///   * <c>Armed=true, ReadFailed=false</c> ⇒ 正常，<c>Before</c> 有效。
        /// 不再用 <c>float.NaN</c> 当"未武装"的哨兵，避免与读失败混形。
        /// </summary>
        internal struct St
        {
            internal int Id;
            internal bool Armed;
            internal bool ReadFailed;
            /// <summary>true = 本行走"诊断关时的限量采样"通道（不是完整观察）。</summary>
            internal bool Sample;
            internal float Before;
        }

        internal static string F(float v)
        {
            if (float.IsNaN(v)) return "nan";
            if (float.IsPositiveInfinity(v)) return "inf";
            if (float.IsNegativeInfinity(v)) return "-inf";
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>HP 的日志形态：读失败显式成 <c>readfail</c>，不与 <c>nan</c> 混。</summary>
        internal static string HpText(in St st)
        {
            return st.ReadFailed ? "readfail" : F(st.Before);
        }

        /// <summary>只有真正武装且读成功时才给 delta；否则返回 <c>null</c>（输出端写 delta=na）。</summary>
        internal static string DeltaText(in St st, bool afterOk, float after)
        {
            if (!st.Armed || st.ReadFailed || !afterOk) return null;
            return F(after - st.Before);
        }

        /// <summary>16 位包字段的统一十六进制形态（<c>bits</c> = 观察 Prefix 当时读到的位模式）。</summary>
        internal static string Bits(ushort v)
        {
            return "0x" + v.ToString("X4", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// 按类配额：每一类自己有容量，早期空射/纯回血不会把其它阶段的额度吃掉。
        /// 命中返回 true（调用方继续），超出返回 false（调用方<b>立刻返回</b>，不再读 HP/包、不再拼字符串）。
        /// 无锁快路径：总量一旦达到硬上限，后续调用连锁都不取（热路径必须便宜）。
        /// </summary>
        internal static bool Claim(string kind, int perKindLimit)
        {
            if (string.IsNullOrEmpty(kind)) return false;
            if (_fastTotal >= HardTotalCap) return false;
            lock (Gate)
            {
                int seen;
                ByKind.TryGetValue(kind, out seen);
                if (seen >= perKindLimit) return false;
                ByKind[kind] = seen + 1;
                _total++;
                _fastTotal = _total;
                return true;
            }
        }

        /// <summary>总量硬上限（每类 8 × 5 类 + 余量）；只用于无锁快路径。</summary>
        private const int HardTotalCap = 64;

        internal static int Total
        {
            get { lock (Gate) { return _total; } }
            private set { lock (Gate) { _total = value; } }
        }

        internal static int CountOf(string kind)
        {
            lock (Gate)
            {
                int seen;
                ByKind.TryGetValue(kind, out seen);
                return seen;
            }
        }

        private static readonly object Gate = new object();
        private static readonly System.Collections.Generic.Dictionary<string, int> ByKind =
            new System.Collections.Generic.Dictionary<string, int>();

        /// <summary>测试专用：配额状态复位（生产运行期不调用）。</summary>
        internal static void ResetClaims()
        {
            lock (Gate)
            {
                ByKind.Clear();
                _total = 0;
                _fastTotal = 0;
            }
        }

        /// <summary>无锁快路径用的总量镜像（volatile 读，避免耗尽后仍取锁）。</summary>
        private static volatile int _fastTotal;
        private static int _total;
    }
}
