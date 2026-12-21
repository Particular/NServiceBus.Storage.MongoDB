namespace NServiceBus.Storage.MongoDB.Tests;

static class NativeAotSimulation
{
    public static void Enable() => OutboxNativeAot.ForceForTesting = true;
}
