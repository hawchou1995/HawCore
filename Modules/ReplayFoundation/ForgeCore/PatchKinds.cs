#nullable disable warnings
using System;

namespace HawReplayFoundation;

[Flags]
internal enum PatchKinds
{
	None = 0,
	Prefix = 1,
	Postfix = 2,
	Finalizer = 4
}
