using System.Collections.Generic;
using System.Text;

namespace HawCore;

// 日志隐私：写给日志的长数字标识（例如 17 位的 Steam 账号码）换成进程内匿名短号 P1、P2……
// 同一个值在整条进程里始终拿到同一个短号，所以 HawCore.CombatPanel 与 ForgeCore 两条日志出口可以互相对上。
// 只有写给日志的文本经过这里：调用方传进来的字符串、协议帧、统计、配置和内存里的原始标识一律不动。
internal static class LogIds
{
    // 对这两个日志出口的连续长数字做保守脱敏，保留常规短计数和带 0x 前缀的地址。
    private const int MinDigits = 15;

    private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(System.StringComparer.Ordinal);

    private static int _next = 1;

    internal static string Shorten(string message)
    {
        if (string.IsNullOrEmpty(message)) return message;
        StringBuilder? text = null;
        int copied = 0;
        int index = 0;
        while (index < message.Length)
        {
            if (!IsDigit(message[index])) { index++; continue; }
            int start = index;
            while (index < message.Length && IsDigit(message[index])) index++;
            if (index - start < MinDigits || IsHexLiteral(message, start)) continue;
            text ??= new StringBuilder(message.Length);
            text.Append(message, copied, start - copied);
            text.Append(Alias(message.Substring(start, index - start)));
            copied = index;
        }
        if (text == null) return message;
        text.Append(message, copied, message.Length - copied);
        return text.ToString();
    }

    private static bool IsDigit(char value) => value >= '0' && value <= '9';

    // `0x12345678901234567` 这类十六进制字面量是地址而不是账号码，不动它。
    private static bool IsHexLiteral(string message, int start)
    {
        return start >= 2 && (message[start - 1] == 'x' || message[start - 1] == 'X') && message[start - 2] == '0';
    }

    private static string Alias(string value)
    {
        lock (Aliases)
        {
            if (!Aliases.TryGetValue(value, out string? alias))
            {
                alias = "P" + _next++;
                Aliases.Add(value, alias);
            }
            return alias;
        }
    }
}
