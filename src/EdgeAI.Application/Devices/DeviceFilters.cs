using EdgeAI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Devices;

/// <summary>Names of the query filters on <see cref="Device"/>, so a query can lift one without lifting the other.</summary>
public static class DeviceFilters
{
    /// <summary>Tenant isolation. Never lifted by a service.</summary>
    public const string Organisation = "organisation";

    /// <summary>Hides decommissioned devices.</summary>
    public const string InService = "in-service";

    /// <summary>Devices of the current organisation including decommissioned ones: for the device list on request, the detail page and re-registration.</summary>
    public static IQueryable<Device> WithDecommissioned(this IQueryable<Device> devices) => devices.IgnoreQueryFilters([InService]);
}
