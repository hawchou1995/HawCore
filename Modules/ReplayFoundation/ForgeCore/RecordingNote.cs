#nullable disable warnings
namespace HawReplayFoundation;

public readonly record struct RecordingNote(string ModId, string Kind, string Payload, bool Mark);
