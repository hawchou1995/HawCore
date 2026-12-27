#nullable disable warnings
using System;
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct SteamParamStringArray_t
{
	public IntPtr m_ppStrings;

	public int m_nNumStrings;
}
