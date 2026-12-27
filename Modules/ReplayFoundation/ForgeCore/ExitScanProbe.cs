#nullable disable warnings
using System;
using System.Collections.Generic;

namespace HawReplayFoundation;

internal sealed record ExitScanProbe(string Source, long Identity, Func<bool> IsActive, Func<bool> IsSolved, Action Deactivate, IReadOnlyList<ExitScanScannerProbe> Scanners);
