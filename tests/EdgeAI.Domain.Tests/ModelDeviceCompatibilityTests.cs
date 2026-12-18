using EdgeAI.Domain.Rules;

namespace EdgeAI.Domain.Tests;

public class ModelDeviceCompatibilityTests
{
    private static readonly ModelRequirements Model = new("onnxruntime", new Dictionary<string, long> { ["ai.onnx"] = 13 }, ["ai.onnx"], 4 * 1024 * 1024, 200,
        ["x64", "arm64"], [], null, []);

    private static ExecutorFacts Computer(string name = "gateway-1", bool? runsModels = true, string? architecture = "arm64", long? memory = 2048, long? storage = 4000,
        IReadOnlyList<string>? runtimes = null, long? opset = 21) =>
        new(Guid.NewGuid(), name, runsModels, architecture, "linux", runtimes ?? ["onnxruntime"], opset is null ? null : new Dictionary<string, long> { ["ai.onnx"] = opset.Value }, ["CPUExecutionProvider"], memory, storage);

    private static ExecutorFacts Plc() => new(Guid.NewGuid(), "plc-7", false, null, null, null, null, null, null, null);

    private static SourceFacts Direct(ExecutorFacts device, InputDataState input = InputDataState.Matches) => new(device, input, null, null, null, null);

    [Fact]
    public void A_device_with_the_agent_and_all_facts_known_runs_the_model_itself()
    {
        var device = Computer();
        var report = ModelDeviceCompatibility.Evaluate(Model, Direct(device));

        Assert.Equal("DIRECT_EXECUTION_SUPPORTED", report.Code);
        Assert.Equal(ExecutionPath.Direct, report.Path);
        Assert.Equal(device.DeviceId, report.ExecutionDeviceId);
        Assert.All(report.Checks, c => Assert.Equal(CheckOutcome.Pass, c.Outcome));
    }

    [Fact]
    public void A_plc_is_served_through_its_gateway_and_stays_the_source()
    {
        var plc = Plc();
        var gateway = Computer();
        var report = ModelDeviceCompatibility.Evaluate(Model, new SourceFacts(plc, InputDataState.Matches, null, gateway, true, null));

        Assert.Equal("GATEWAY_EXECUTION_REQUIRED", report.Code);
        Assert.Equal(ExecutionPath.Gateway, report.Path);
        Assert.Equal(gateway.DeviceId, report.ExecutionDeviceId);
        Assert.NotEqual(plc.DeviceId, report.ExecutionDeviceId);
    }

    [Fact]
    public void A_device_that_cannot_run_models_and_has_no_gateway_is_incompatible()
    {
        var report = ModelDeviceCompatibility.Evaluate(Model, Direct(Plc()));

        Assert.Equal("INCOMPATIBLE", report.Code);
        Assert.Equal(ExecutionPath.None, report.Path);
        Assert.Null(report.ExecutionDeviceId);
        Assert.Contains(report.Checks, c => c.Check == "execution" && c.Outcome == CheckOutcome.Fail);
    }

    [Theory]
    [InlineData("architecture")]
    [InlineData("memory")]
    [InlineData("storage")]
    [InlineData("runtime")]
    [InlineData("operator_set")]
    public void One_unknown_fact_is_enough_for_unknown(string missing)
    {
        var device = missing switch
        {
            "architecture" => Computer(architecture: null),
            "memory" => Computer(memory: null),
            "storage" => Computer(storage: null),
            "runtime" => Computer() with { Runtimes = null },
            _ => Computer(opset: null),
        };
        var report = ModelDeviceCompatibility.Evaluate(Model, Direct(device));

        Assert.Equal("COMPATIBILITY_UNKNOWN", report.Code);
        Assert.Contains(report.Checks, c => c.Check == missing && c.Outcome == CheckOutcome.Unknown);
    }

    [Fact]
    public void Unknown_execution_ability_and_unchecked_input_data_are_unknown_not_compatible()
    {
        Assert.Equal("COMPATIBILITY_UNKNOWN", ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(runsModels: null))).Code);
        Assert.Equal("COMPATIBILITY_UNKNOWN", ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(), InputDataState.Unknown)).Code);
        var neverRead = new SourceFacts(Plc(), InputDataState.Matches, null, Computer(), null, null);
        Assert.Equal("COMPATIBILITY_UNKNOWN", ModelDeviceCompatibility.Evaluate(Model, neverRead).Code);
        var customOperators = Model with { OperatorDomains = ["ai.onnx", "com.microsoft"] };
        Assert.Equal("COMPATIBILITY_UNKNOWN", ModelDeviceCompatibility.Evaluate(customOperators, Direct(Computer())).Code);
        Assert.Equal("COMPATIBILITY_UNKNOWN", ModelDeviceCompatibility.Evaluate(Model with { MemoryRequiredMb = null }, Direct(Computer())).Code);
    }

    [Fact]
    public void A_failed_check_wins_over_unknown_and_names_the_reason()
    {
        var report = ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(architecture: "arm32", memory: null)));
        Assert.Equal("INCOMPATIBLE", report.Code);
        Assert.Contains(report.Checks, c => c.Check == "architecture" && c.Reason.Contains("arm32", StringComparison.Ordinal));

        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(opset: 11))).Code);
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(memory: 128))).Code);
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(storage: 2))).Code);
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(runtimes: ["tflite"]))).Code);
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(), InputDataState.NoMapping)).Code);
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model with { RequiredExecutionProvider = "CUDAExecutionProvider" }, Direct(Computer())).Code);
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model with { ExternalFilesMissing = ["weights.bin"] }, Direct(Computer())).Code);
        var deadLink = new SourceFacts(Plc(), InputDataState.Matches, null, Computer(), false, "Modbus connection to plc-7 timed out.");
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model, deadLink).Code);
        var weakGateway = new SourceFacts(Plc(), InputDataState.Matches, null, Computer(runsModels: false), true, null);
        Assert.Equal("INCOMPATIBLE", ModelDeviceCompatibility.Evaluate(Model, weakGateway).Code);
    }

    [Fact]
    public void Tight_memory_and_preprocessing_are_warnings()
    {
        var tight = ModelDeviceCompatibility.Evaluate(Model, Direct(Computer(memory: 300)));
        Assert.Equal("COMPATIBLE_WITH_WARNING", tight.Code);
        Assert.Equal(ExecutionPath.Direct, tight.Path);

        var viaGateway = ModelDeviceCompatibility.Evaluate(Model, new SourceFacts(Plc(), InputDataState.NeedsPreprocessing, "Registers are scaled by 0.1.", Computer(), true, null));
        Assert.Equal("COMPATIBLE_WITH_WARNING", viaGateway.Code);
        Assert.Equal(ExecutionPath.Gateway, viaGateway.Path);
        Assert.Contains(viaGateway.Checks, c => c.Reason == "Registers are scaled by 0.1.");
    }
}
