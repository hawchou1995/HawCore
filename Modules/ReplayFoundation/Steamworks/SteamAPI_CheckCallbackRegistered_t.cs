#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
public delegate void SteamAPI_CheckCallbackRegistered_t(int iCallbackNum);
