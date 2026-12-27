#nullable disable warnings
using System;
using System.Collections.Generic;

namespace HawReplayFoundation;

public sealed class NativeDataBlockAuditException : Exception
{
	public IReadOnlyList<string> Problems { get; }

	internal NativeDataBlockAuditException(Exception error, IReadOnlyList<string> problems)
		: base("Native tables do not match the data block ledger after a rollback: " + string.Join("; ", problems), error)
	{
		Problems = problems;
	}
}
