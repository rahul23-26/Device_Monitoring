using EdgeAI.Application.SystemConfig;
using Microsoft.Extensions.Options;

namespace EdgeAI.Infrastructure.Messaging;

/// <summary>Set by the bridge when its session with the broker starts or ends.</summary>
public sealed class BrokerStatus(IOptions<MqttOptions> options, TimeProvider clock) : IBrokerStatus
{
    private volatile BrokerStateDto _current = new(options.Value.Enabled, false, null);

    public BrokerStateDto Current => _current;

    public void Set(bool connected)
    {
        if (_current.Connected != connected)
        {
            _current = _current with { Connected = connected, Since = clock.GetUtcNow() };
        }
    }
}
