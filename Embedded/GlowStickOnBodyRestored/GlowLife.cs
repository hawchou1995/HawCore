namespace GlowStickOnBodyRestored
{
    // 纯逻辑层：不引用 UnityEngine，可被 tests\GlowStickOnBodyRestored.Smoke 直接编译断言。
    // 荧光棒寿命的状态机常量来自游戏的 eFadeState 枚举：
    //   Zero=0（未点亮）/ FadeIn=1（淡入起点）/ One=2（稳定点燃）/ FadeOut=3（淡出）/ Done=4（消失）
    internal enum GlowAction
    {
        None = 0,      // 不动
        KeepAlive = 1, // 钉住寿命基线，别让它被耗尽
        Revive = 2     // 已经被判死刑（FadeOut/Done）→ 拉回稳定点燃
    }

    internal static class GlowLife
    {
        public const int StateZero = 0;
        public const int StateFadeIn = 1;
        public const int StateOne = 2;
        public const int StateFadeOut = 3;
        public const int StateDone = 4;

        public const float MinMultiplier = 0.1f;

        // 是否该管这支棒：总开关打开，且（不限挂身 或 这支确实挂身）
        public static bool ShouldManage(bool enabled, bool onlyMounted, bool isMounted)
        {
            return enabled && (!onlyMounted || isMounted);
        }

        // 这支棒是不是"已被新棒顶替"（那种情况要保留原版淡出，不然胸口会堆一串常亮）
        public static bool IsSuperseded(bool exists, bool valid)
        {
            return exists && !valid;
        }

        // 要不要续命 / 救回来
        public static GlowAction Decide(bool manage, bool superseded, int stateValue)
        {
            if (!manage || superseded)
            {
                return GlowAction.None;
            }
            if (stateValue == StateFadeOut || stateValue == StateDone)
            {
                return GlowAction.Revive;
            }
            if (stateValue == StateOne || stateValue == StateFadeIn)
            {
                return GlowAction.KeepAlive;
            }
            return GlowAction.None; // Zero：还没点亮，别去动它
        }

        // 寿命倍率：夹紧到 >= 0.1，非有限值当 1
        public static float ClampMultiplier(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                return 1f;
            }
            return value < MinMultiplier ? MinMultiplier : value;
        }

        // 目标寿命 = 基线 × 倍率；基线非法时退回当前值
        public static float TargetLifeTime(float baseline, float current, float multiplier)
        {
            float baseValue = (baseline > 0f && !float.IsNaN(baseline) && !float.IsInfinity(baseline)) ? baseline : current;
            if (baseValue <= 0f || float.IsNaN(baseValue) || float.IsInfinity(baseValue))
            {
                return current;
            }
            return baseValue * ClampMultiplier(multiplier);
        }
    }
}
