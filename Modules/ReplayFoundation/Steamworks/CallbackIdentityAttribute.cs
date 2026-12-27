#nullable disable warnings
using System;

namespace HawReplaySteamworks;

[AttributeUsage(AttributeTargets.Struct, AllowMultiple = false)]
internal class CallbackIdentityAttribute : Attribute
{
	public int Identity { get; set; }

	public CallbackIdentityAttribute(int callbackNum)
	{
		Identity = callbackNum;
	}
}
