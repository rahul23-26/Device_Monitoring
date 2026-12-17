using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;

namespace EdgeAI.Domain.StateMachines;

/// <summary>
/// Uploaded → Packaged → Signed → Verified → Released → Deprecated; Revoked from any state after Signed.
/// A specification change before release returns the version to Uploaded (the package no longer describes it).
/// </summary>
public static class ModelVersionLifecycle
{
    private static readonly IReadOnlyDictionary<ModelVersionStatus, ModelVersionStatus[]> Transitions = new Dictionary<ModelVersionStatus, ModelVersionStatus[]>
    {
        [ModelVersionStatus.Uploaded] = [ModelVersionStatus.Packaged],
        // Re-packaging after a spec change returns to Packaged and invalidates the signature.
        [ModelVersionStatus.Packaged] = [ModelVersionStatus.Signed, ModelVersionStatus.Packaged, ModelVersionStatus.Uploaded],
        [ModelVersionStatus.Signed] = [ModelVersionStatus.Verified, ModelVersionStatus.Packaged, ModelVersionStatus.Uploaded, ModelVersionStatus.Revoked],
        [ModelVersionStatus.Verified] = [ModelVersionStatus.Released, ModelVersionStatus.Packaged, ModelVersionStatus.Uploaded, ModelVersionStatus.Revoked],
        [ModelVersionStatus.Released] = [ModelVersionStatus.Deprecated, ModelVersionStatus.Revoked],
        [ModelVersionStatus.Deprecated] = [ModelVersionStatus.Released, ModelVersionStatus.Revoked],
        [ModelVersionStatus.Revoked] = [],
    };

    public static bool CanTransition(ModelVersionStatus from, ModelVersionStatus to) =>
        Transitions.TryGetValue(from, out var allowed) && allowed.Contains(to);

    public static void EnsureTransition(ModelVersionStatus from, ModelVersionStatus to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidStateTransitionException("ModelVersion", from.ToString(), to.ToString());
        }
    }

    /// <summary>Only Released versions may be selected for a new campaign (acceptance: signature verified before deployment).</summary>
    public static bool IsDeployable(ModelVersionStatus status) => status == ModelVersionStatus.Released;

    /// <summary>Specs and compatibility may change until the package is verified.</summary>
    public static bool IsEditable(ModelVersionStatus status) =>
        status is ModelVersionStatus.Uploaded or ModelVersionStatus.Packaged or ModelVersionStatus.Signed or ModelVersionStatus.Verified;
}
