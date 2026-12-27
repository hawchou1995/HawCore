#nullable disable warnings
using System.Runtime.InteropServices;
using System.Text;

namespace HawReplaySteamworks;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void SteamAPIWarningMessageHook_t(int nSeverity, StringBuilder pchDebugText);
