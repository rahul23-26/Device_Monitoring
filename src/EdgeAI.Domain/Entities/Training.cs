using EdgeAI.Domain.Common;
using EdgeAI.Domain.Enums;

namespace EdgeAI.Domain.Entities;

/// <summary>
/// The readings one device sent for training, for one set of features. A device that starts delivering other readings (another
/// sensor source) gets a second dataset; models are only trained on readings of the same features.
/// </summary>
public class TrainingDataset : Entity
{
    public Guid DeviceId { get; set; }
    /// <summary>Short hash of the sorted feature names: the same features give the same key on every device.</summary>
    public required string SchemaKey { get; set; }
    /// <summary>Feature names in ordinal order, the order of every reading's values (and of a model's input).</summary>
    public required IList<string> Features { get; set; }
    public long SampleCount { get; set; }
    public DateTimeOffset? FirstReadingAt { get; set; }
    public DateTimeOffset? LastReadingAt { get; set; }
    /// <summary>Readings the agent holds on the device for its own training, as it last reported.</summary>
    public long? DeviceSampleCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Device Device { get; set; } = null!;
}

/// <summary>One reading of a training dataset (one every 10 seconds by default).</summary>
public class TrainingReading
{
    public long Id { get; set; }
    public Guid DatasetId { get; set; }
    public DateTimeOffset Ts { get; set; }
    public required double[] Values { get; set; }

    public TrainingDataset Dataset { get; set; } = null!;
}

/// <summary>
/// One automatic training: on a device (a model of its own readings) or on the platform (a model shared by devices of one kind and
/// the same readings). Holds what was trained on, how the model did on readings it was not trained on, and what became of it.
/// </summary>
public class TrainingRun : Entity
{
    public TrainingScope Scope { get; set; }
    public TrainingLocation TrainedOn { get; set; }
    /// <summary>The device of a device model; null for a shared model.</summary>
    public Guid? DeviceId { get; set; }
    public Guid? DeviceClassId { get; set; }
    /// <summary>Category of the device type, when the devices have a type.</summary>
    public Guid? DeviceCategoryId { get; set; }
    /// <summary>Devices whose readings were used (one for a device model).</summary>
    public IList<string> DeviceCodes { get; set; } = [];
    public required string SchemaKey { get; set; }
    /// <summary>The model's input features, ordinal order.</summary>
    public required IList<string> Features { get; set; }
    /// <summary>Readings left out of a shared model because they describe the machine rather than its behaviour.</summary>
    public IList<string> LeftOut { get; set; } = [];
    public int Samples { get; set; }
    public int TrainingSamples { get; set; }
    public int HoldoutSamples { get; set; }
    public int? Components { get; set; }
    public double? ExplainedVariance { get; set; }
    /// <summary>The model's own anomaly threshold (3 x the 99th percentile of its training scores, at least 1).</summary>
    public double? Threshold { get; set; }
    /// <summary>Share of the held-out (newest) readings the new model flagged.</summary>
    public double? FalseAlarmRate { get; set; }
    /// <summary>The same for the model the device ran, on the same readings; null when it ran none.</summary>
    public double? CurrentFalseAlarmRate { get; set; }
    public string? CurrentModelVersion { get; set; }
    public TrainingRunStatus Status { get; set; }
    /// <summary>Why the run ended as it did, in words.</summary>
    public required string Reason { get; set; }
    /// <summary>JSON details: the training report, and for a shared model the result on every device.</summary>
    public string Metrics { get; set; } = "{}";
    /// <summary>The ONNX file while it waits to be registered; removed once it is a model version.</summary>
    public string? ModelObjectKey { get; set; }
    /// <summary>JSON feature baseline of the training readings, for the model version (drift).</summary>
    public string? BaselineStats { get; set; }
    public Guid? ModelId { get; set; }
    public Guid? ModelVersionId { get; set; }
    public Guid? CampaignId { get; set; }
    /// <summary>The agent's id of the run: a report sent twice is stored once.</summary>
    public Guid? AgentRunId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Device? Device { get; set; }
}
