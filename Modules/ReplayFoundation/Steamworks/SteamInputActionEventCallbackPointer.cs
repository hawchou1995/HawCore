#nullable disable warnings
using System;
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void SteamInputActionEventCallbackPointer(IntPtr SteamInputActionEvent);
