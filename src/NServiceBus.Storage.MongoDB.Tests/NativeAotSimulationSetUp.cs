namespace NServiceBus.Storage.MongoDB.Tests;

using System;
using NUnit.Framework;

[SetUpFixture]
public class NativeAotSimulationSetUp
{
    // Runs the tests that use the default load context on the Native AOT outbox path, for example the OutboxStorageTest fixture.
    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("NServiceBusStorageMongoDB_SimulateNativeAot"), "true", StringComparison.OrdinalIgnoreCase))
        {
            NativeAotSimulation.Enable();
        }
    }
}
