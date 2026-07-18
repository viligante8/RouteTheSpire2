namespace RouteTheSpire2.Core.Reader;

/// <summary>
/// Thrown by the native Godot reader when the version-keyed struct offsets for the
/// running Godot version have not been calibrated yet (placeholders in the manifest).
/// The engine catches this like any reader error and yields a save-only snapshot, so
/// the app stays alive and self-diagnoses instead of crashing. See PROGRESS.md.
/// </summary>
public sealed class ReaderNotCalibratedException(string message) : Exception(message);
