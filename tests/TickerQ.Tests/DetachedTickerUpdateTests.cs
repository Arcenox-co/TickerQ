using System;
using TickerQ.Utilities.Entities;
using TickerQ.Utilities.Infrastructure;
using Xunit;

namespace TickerQ.Tests;

public class DetachedTickerUpdateTests
{
    [Fact]
    public void StandaloneUpdate_RoundTripsStoreAssignedRootAndSupportsLegacyRows()
    {
        var current = new TimeTickerEntity();
        var update = new TimeTickerEntity { Id = current.Id };
        Assert.True(TimeTickerConfigurationSnapshot.TryBindForUpdate(current, update));
        Assert.Null(update.ChainRootId);

        current.ChainRootId = current.Id;
        Assert.True(TimeTickerConfigurationSnapshot.TryBindForUpdate(current, update));
        Assert.Equal(current.Id, update.ChainRootId);
    }

    [Fact]
    public void StandaloneUpdate_StillRequiresMatchingExecutionAndChainState()
    {
        var current = new TimeTickerEntity();
        current.ChainRootId = current.Id;
        var update = new TimeTickerEntity { Id = current.Id };
        current.AcquisitionToken = Guid.NewGuid();
        Assert.False(TimeTickerConfigurationSnapshot.TryBindForUpdate(current, update));
        Assert.Null(update.ChainRootId);
        current.AcquisitionToken = null;
        current.ChainGeneration = Guid.NewGuid();
        Assert.False(TimeTickerConfigurationSnapshot.TryBindForUpdate(current, update));
        current.ChainGeneration = null;
        current.ParentId = Guid.NewGuid();
        current.ChainRootId = current.ParentId;
        Assert.False(TimeTickerConfigurationSnapshot.TryBindForUpdate(current, update));
    }
}
