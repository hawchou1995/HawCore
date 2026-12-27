#nullable disable warnings
using System;

namespace HawReplayFoundation;

internal sealed record ExitScanScannerProbe(string Name, Func<ExitScanScannerState> Read, Action Stop);
