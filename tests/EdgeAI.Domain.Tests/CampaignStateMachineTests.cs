using EdgeAI.Domain.Enums;
using EdgeAI.Domain.Exceptions;
using EdgeAI.Domain.StateMachines;

namespace EdgeAI.Domain.Tests;

public class CampaignStateMachineTests
{
    [Theory]
    [InlineData(CampaignStatus.Draft, CampaignStatus.InProgress)]
    [InlineData(CampaignStatus.Draft, CampaignStatus.Scheduled)]
    [InlineData(CampaignStatus.Scheduled, CampaignStatus.InProgress)]
    [InlineData(CampaignStatus.InProgress, CampaignStatus.Canary)]
    [InlineData(CampaignStatus.Canary, CampaignStatus.InProgress)]
    [InlineData(CampaignStatus.InProgress, CampaignStatus.Successful)]
    [InlineData(CampaignStatus.Canary, CampaignStatus.Failed)]
    [InlineData(CampaignStatus.Failed, CampaignStatus.RollingBack)]
    [InlineData(CampaignStatus.RollingBack, CampaignStatus.RolledBack)]
    [InlineData(CampaignStatus.Successful, CampaignStatus.RollingBack)]
    public void Allows_the_documented_happy_and_failure_paths(CampaignStatus from, CampaignStatus to)
    {
        Assert.True(CampaignStateMachine.CanTransition(from, to));
        CampaignStateMachine.EnsureTransition(from, to);
    }

    [Theory]
    [InlineData(CampaignStatus.Draft, CampaignStatus.Successful)]
    [InlineData(CampaignStatus.Draft, CampaignStatus.Canary)]
    [InlineData(CampaignStatus.RolledBack, CampaignStatus.InProgress)]
    [InlineData(CampaignStatus.Cancelled, CampaignStatus.InProgress)]
    [InlineData(CampaignStatus.Successful, CampaignStatus.Canary)]
    [InlineData(CampaignStatus.Failed, CampaignStatus.Successful)]
    public void Rejects_illegal_transitions(CampaignStatus from, CampaignStatus to)
    {
        Assert.False(CampaignStateMachine.CanTransition(from, to));
        var ex = Assert.Throws<InvalidStateTransitionException>(() => CampaignStateMachine.EnsureTransition(from, to));
        Assert.Equal(from.ToString(), ex.From);
        Assert.Equal(to.ToString(), ex.To);
    }

    [Fact]
    public void Terminal_states_have_no_outgoing_transitions()
    {
        foreach (var terminal in new[] { CampaignStatus.RolledBack, CampaignStatus.Cancelled })
        {
            Assert.True(CampaignStateMachine.IsTerminal(terminal));
            foreach (var to in Enum.GetValues<CampaignStatus>())
            {
                Assert.False(CampaignStateMachine.CanTransition(terminal, to));
            }
        }
    }
}

public class TargetStateMachineTests
{
    [Fact]
    public void Full_install_path_is_legal()
    {
        var path = new[]
        {
            TargetStatus.Pending, TargetStatus.Notified, TargetStatus.Downloading, TargetStatus.Verifying,
            TargetStatus.Installing, TargetStatus.Installed, TargetStatus.Healthy,
        };
        for (var i = 1; i < path.Length; i++)
        {
            TargetStateMachine.EnsureTransition(path[i - 1], path[i]);
        }
    }

    [Theory]
    [InlineData(TargetStatus.Notified)]
    [InlineData(TargetStatus.Installing)]
    [InlineData(TargetStatus.Healthy)]
    [InlineData(TargetStatus.Failed)]
    public void Any_state_after_notification_can_be_rolled_back(TargetStatus from)
    {
        Assert.True(TargetStateMachine.RequiresRollback(from));
        Assert.True(TargetStateMachine.CanTransition(from, TargetStatus.RolledBack));
    }

    [Fact]
    public void Pending_and_skipped_do_not_require_rollback()
    {
        Assert.False(TargetStateMachine.RequiresRollback(TargetStatus.Pending));
        Assert.False(TargetStateMachine.RequiresRollback(TargetStatus.Skipped));
        Assert.False(TargetStateMachine.CanTransition(TargetStatus.Pending, TargetStatus.RolledBack));
    }

    [Fact]
    public void Healthy_cannot_go_back_to_downloading()
    {
        Assert.Throws<InvalidStateTransitionException>(() => TargetStateMachine.EnsureTransition(TargetStatus.Healthy, TargetStatus.Downloading));
    }
}

public class ModelVersionLifecycleTests
{
    [Fact]
    public void Only_released_versions_are_deployable()
    {
        foreach (var status in Enum.GetValues<ModelVersionStatus>())
        {
            Assert.Equal(status == ModelVersionStatus.Released, ModelVersionLifecycle.IsDeployable(status));
        }
    }

    [Fact]
    public void Lifecycle_follows_upload_package_sign_verify_release()
    {
        ModelVersionLifecycle.EnsureTransition(ModelVersionStatus.Uploaded, ModelVersionStatus.Packaged);
        ModelVersionLifecycle.EnsureTransition(ModelVersionStatus.Packaged, ModelVersionStatus.Signed);
        ModelVersionLifecycle.EnsureTransition(ModelVersionStatus.Signed, ModelVersionStatus.Verified);
        ModelVersionLifecycle.EnsureTransition(ModelVersionStatus.Verified, ModelVersionStatus.Released);
        ModelVersionLifecycle.EnsureTransition(ModelVersionStatus.Released, ModelVersionStatus.Deprecated);
    }

    [Theory]
    [InlineData(ModelVersionStatus.Uploaded, ModelVersionStatus.Signed)]
    [InlineData(ModelVersionStatus.Uploaded, ModelVersionStatus.Released)]
    [InlineData(ModelVersionStatus.Packaged, ModelVersionStatus.Released)]
    [InlineData(ModelVersionStatus.Signed, ModelVersionStatus.Released)]
    [InlineData(ModelVersionStatus.Revoked, ModelVersionStatus.Released)]
    public void Cannot_skip_signing_or_verification(ModelVersionStatus from, ModelVersionStatus to)
    {
        Assert.Throws<InvalidStateTransitionException>(() => ModelVersionLifecycle.EnsureTransition(from, to));
    }

    [Fact]
    public void Repackaging_a_signed_version_invalidates_it_back_to_packaged()
    {
        Assert.True(ModelVersionLifecycle.CanTransition(ModelVersionStatus.Verified, ModelVersionStatus.Packaged));
    }
}
