namespace Briosa.Worker.Control;

/// <summary>
/// Why an output value is unavailable. It is value-free and crosses the private
/// channel, so the host can report each output precisely after an SDK call fault.
/// </summary>
public enum WorkerUnavailableOutputReason
{
    /// <summary>The getter did not deliver a usable value; no more specific reason.</summary>
    None = 0,

    /// <summary>The output getter threw after MP success.</summary>
    SdkCallFaulted = 1,

    /// <summary>The getter delivered a value that the private channel cannot encode.</summary>
    EncodingRejected = 2,

    /// <summary>
    /// A reference-list getter returned false after MP success. It does not say why
    /// SpatialAnalyzer refused, and it is not evidence that the list has no entries.
    /// </summary>
    GetterRefused = 3,

    /// <summary>
    /// A reference-list getter returned true with a value the worker could not decode
    /// as that list. A list delivered without entries is retrieved, not malformed.
    /// </summary>
    ValueMalformed = 4,

    // Single-name getters use the output kind to distinguish an object
    // diagnostic from an item diagnostic. No returned text crosses the channel.
    NameGetterRejected = 5,
    NameCollectionMissing = 6,
    NameMissing = 7,
    NameTypeOmitted = 8,
    NameTypeUnrecognized = 9
}
