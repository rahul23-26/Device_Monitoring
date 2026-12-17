using EdgeAI.Application.Evaluations;
using Microsoft.ML.OnnxRuntime;

namespace EdgeAI.Infrastructure.Inference;

public sealed class OnnxModelRunner : IModelRunner
{
    public IModelSession Open(string filePath, string inputName, string outputName, IReadOnlyList<int> inputShape)
    {
        ArgumentNullException.ThrowIfNull(inputShape);
        try
        {
            using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            var session = new InferenceSession(filePath, options);
            if (session.InputNames.Contains(inputName) && session.OutputNames.Contains(outputName))
            {
                return new Session(session, inputName, outputName, [.. inputShape.Select(d => (long)d)]);
            }

            var names = $"the model has inputs [{string.Join(", ", session.InputNames)}] and outputs [{string.Join(", ", session.OutputNames)}]";
            session.Dispose();
            throw new ModelRunException($"The description names {inputName} -> {outputName}, but {names}.");
        }
        catch (OnnxRuntimeException ex)
        {
            throw new ModelRunException("ONNX Runtime could not load the model: " + ex.Message, ex);
        }
    }

    private sealed class Session(InferenceSession session, string inputName, string outputName, long[] shape) : IModelSession
    {
        private readonly RunOptions _options = new();

        public float Run(float[] input)
        {
            try
            {
                using var tensor = OrtValue.CreateTensorValueFromMemory(input, shape);
                using var results = session.Run(_options, new Dictionary<string, OrtValue> { [inputName] = tensor }, [outputName]);
                var values = results[0].GetTensorDataAsSpan<float>();
                return values.Length == 0 ? float.NaN : values[0];
            }
            catch (OnnxRuntimeException ex)
            {
                throw new ModelRunException("The model failed while running: " + ex.Message, ex);
            }
        }

        public void Dispose()
        {
            _options.Dispose();
            session.Dispose();
        }
    }
}
