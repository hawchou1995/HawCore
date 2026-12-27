#nullable disable warnings
using System.Runtime.InteropServices;
using System.Text;

namespace HawReplaySteamworks;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void FSteamNetworkingSocketsDebugOutput(ESteamNetworkingSocketsDebugOutputType nType, StringBuilder pszMsg);
