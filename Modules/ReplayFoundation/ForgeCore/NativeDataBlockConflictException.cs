#nullable disable warnings
using System;

namespace HawReplayFoundation;

public sealed class NativeDataBlockConflictException : Exception
{
	internal NativeDataBlockConflictException(string message)
		: base(message)
	{
	}
}
