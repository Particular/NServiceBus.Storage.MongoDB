using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using NServiceBus.Features;
using NServiceBus.Installation;
using NServiceBus.MessageMutator;
using NServiceBus.Pipeline;
using NServiceBus.TransactionalSession;

using NServiceBus.Configuration.AdvancedExtensibility;

using var temporaryStorage = new TemporaryStorage();

var configuration = new EndpointConfiguration("TrimmedEndpoint");
string? startupDiagnostics = null;
configuration.CustomDiagnosticsWriter((diagnostics, _) =>
{
    startupDiagnostics = diagnostics;
    return Task.CompletedTask;
});
configuration.AssemblyScanner().Disable = true;
configuration.UseSerialization<SystemJsonSerializer>().Options(new JsonSerializerOptions
{
    TypeInfoResolver = TrimmedEndpointJsonContext.Default
});
var storageDirectory = Path.Combine(temporaryStorage.Path, "transport");
var transport = configuration.UseTransport<LearningTransport>();
transport.StorageDirectory(storageDirectory);
transport.Transactions(TransportTransactionMode.ReceiveOnly);

const string databaseName = "TrimmedEndpoint";
var connectionString = Environment.GetEnvironmentVariable("NServiceBusStorageMongoDB_ConnectionString");
var mongoClient = string.IsNullOrWhiteSpace(connectionString) ? new MongoClient() : new MongoClient(connectionString);
await mongoClient.DropDatabaseAsync(databaseName);
var database = mongoClient.GetDatabase(databaseName);
configuration.UsePersistence<MongoPersistence>()
    .MongoClient(mongoClient)
    .DatabaseName(databaseName)
    .EnableTransactionalSession();
// The MongoDB driver cannot build its BSON serializers for the outbox under Native AOT.
var outboxEnabled = RuntimeFeature.IsDynamicCodeSupported;
if (outboxEnabled)
{
    configuration.EnableOutbox();
}

// Only send-only message types need explicit registration: types handled by AddHandler/AddSaga are
// registered by the generated code, and duplicating them here would mask failures in that automatic path.
// Duplicate registration must be harmless (first registration wins).
configuration.AddMessageType<OutgoingCommand>();
configuration.AddMessageType<OutgoingCommand>();
configuration.AddMessageType<UnobtrusiveCommand>();
configuration.Conventions().DefiningCommandsAs(type =>
    type == typeof(UnobtrusiveCommand) ||
    (type != typeof(ICommand) && typeof(ICommand).IsAssignableFrom(type)));
configuration.EnableFeature<TrimmedScenarioFeature>();
configuration.EnableInstallers();
configuration.AddHandler<MyHandler>();
// Exercise the typed replacement APIs so their trimming-sensitive, annotated paths are covered.
configuration.RegisterMessageMutator(new ReplacesIncomingMessageInstance());
configuration.RegisterMessageMutator(new ReplacesOutgoingMessage());
configuration.AddSaga<OrderSaga>();
configuration.AddHandler<OutboxCommandHandler>();
configuration.AddHandler<OutboxConfirmationHandler>();
configuration.AddHandler<TransactionalSessionCommandHandler>();
configuration.Pipeline.Register("CountCompletedReceives", new CountCompletedReceives(), "Counts completed receives of the outbox scenario message");

var transactionalSessionDocuments = database.GetCollection<BsonDocument>("transactionalsessiondocuments");
await database.CreateCollectionAsync("transactionalsessiondocuments");

var services = new ServiceCollection();
var startableEndpoint = EndpointWithExternallyManagedContainer.Create(configuration, services);
await using var serviceProvider = services.BuildServiceProvider();
var endpoint = await startableEndpoint.Start(serviceProvider);
var strictModeVerified = false;
var transactionalSessionDocumentCommitted = false;
try
{
    IMessageSession session = endpoint;

    // Generated handler path.
    await session.SendLocal<MyCommand>(new MyCommand { SomeValue = "hello" });
    await WaitFor(() => MyHandler.Invoked);

    // Saga start + timeout path.
    await session.SendLocal<StartOrderCommand>(new StartOrderCommand { OrderId = "order-1" });
    await WaitFor(() => OrderSaga.Started && OrderSaga.TimedOut);

    // Saga handle path (correlated via OrderId), which reads the state the timeout stored and completes the saga.
    await session.SendLocal<HandleOrderCommand>(new HandleOrderCommand { OrderId = "order-1" });
    await WaitFor(() => OrderSaga.Handled);

    if (outboxEnabled)
    {
        // Outbox deduplication: the second receive of the same message ID must not invoke the handler again.
        CountCompletedReceives.MessageId = Guid.NewGuid().ToString();
        for (var receive = 1; receive <= 2; receive++)
        {
            var sendOptions = new SendOptions();
            sendOptions.RouteToThisEndpoint();
            sendOptions.SetMessageId(CountCompletedReceives.MessageId);
            await session.Send<OutboxCommand>(new OutboxCommand(), sendOptions);
            var expectedReceives = receive;
            await WaitFor(() => CountCompletedReceives.Completed >= expectedReceives);
        }
        await WaitFor(() => OutboxConfirmationHandler.Invoked);
    }

    // Transactional session: the message and the document written through the session commit together.
    await using (var scope = serviceProvider.CreateAsyncScope())
    {
        var transactionalSession = scope.ServiceProvider.GetRequiredService<ITransactionalSession>();
        await transactionalSession.Open();
        await transactionalSession.SendLocal<TransactionalSessionCommand>(new TransactionalSessionCommand());
        await transactionalSessionDocuments.InsertOneAsync(transactionalSession.SynchronizedStorageSession.GetClientSession(), new BsonDocument("_id", "transactional-session"));
        await transactionalSession.Commit();
    }
    await WaitFor(() => TransactionalSessionCommandHandler.Invoked);
    transactionalSessionDocumentCommitted = await transactionalSessionDocuments.CountDocumentsAsync(new BsonDocument("_id", "transactional-session")) == 1;

    // Outgoing-only AddMessageType path: routing to a non-existent queue exercises metadata + serialization only.
    await session.Send<OutgoingCommand>("NonExistentQueue", new OutgoingCommand { SomeValue = "outgoing" });

    // Unobtrusive message type: AddMessageType was called before the convention was configured, proving that
    // generated registration is evaluated against the finalized conventions in trimmed and AOT deployments.
    await session.Send<UnobtrusiveCommand>("NonExistentQueue", new UnobtrusiveCommand { SomeValue = "unobtrusive" });

    // The endpoint runs with assembly scanning disabled in a trimmed/AOT application, so strict registered-only
    // message metadata mode must be active: sending an unregistered message type has to fail with an actionable
    // error instead of being registered on demand.
    try
    {
        await session.SendLocal<UnregisteredMessage>(new UnregisteredMessage());
    }
    catch (Exception ex)
    {
        strictModeVerified = ContainsStrictModeMessage(ex);
    }
}
finally
{
    await endpoint.Stop();
}

var completedSagaRemoved = await database.GetCollection<BsonDocument>("ordersagadata").CountDocumentsAsync(new BsonDocument("OrderId", "order-1")) == 0;
await mongoClient.DropDatabaseAsync(databaseName);

var startupDiagnosticsVerified = false;
if (startupDiagnostics is not null)
{
    using var diagnosticsDocument = JsonDocument.Parse(startupDiagnostics);
    var root = diagnosticsDocument.RootElement;
    startupDiagnosticsVerified = root.TryGetProperty("Endpoint", out _) &&
                                 root.TryGetProperty("Hosting", out _) &&
                                 root.TryGetProperty("Messages", out _) &&
                                 root.TryGetProperty(TrimmedScenarioFeature.DiagnosticsSectionName, out var featureDiagnostics) &&
                                 featureDiagnostics.TryGetProperty("FeatureConfigured", out var featureConfigured) &&
                                 featureConfigured.GetBoolean();
}

if (!MyHandler.Invoked)
{
    Console.Error.WriteLine("Handler was not invoked.");
    return 1;
}

if (!OrderSaga.Started || !OrderSaga.TimedOut || !OrderSaga.Handled)
{
    Console.Error.WriteLine($"SagaStarted={OrderSaga.Started} SagaTimedOut={OrderSaga.TimedOut} SagaHandled={OrderSaga.Handled}");
    return 2;
}

if (!strictModeVerified)
{
    Console.Error.WriteLine("Strict registered-only message metadata mode was not active.");
    return 3;
}

if (!startupDiagnosticsVerified)
{
    Console.Error.WriteLine("Startup diagnostics did not contain the expected Core and custom feature sections.");
    return 4;
}

if (!TrimmedScenarioInstaller.Invoked || !TrimmedScenarioBehavior.Invoked)
{
    Console.Error.WriteLine($"InstallerInvoked={TrimmedScenarioInstaller.Invoked} BehaviorInvoked={TrimmedScenarioBehavior.Invoked}");
    return 5;
}

if (!ReplacesIncomingMessageInstance.Replaced || !MyHandler.ReceivedReplacedInstance || !ReplacesOutgoingMessage.Replaced)
{
    Console.Error.WriteLine($"IncomingReplaced={ReplacesIncomingMessageInstance.Replaced} HandlerReceivedReplacedInstance={MyHandler.ReceivedReplacedInstance} OutgoingReplaced={ReplacesOutgoingMessage.Replaced}");
    return 6;
}

if (!OrderSaga.ReadStoredTimeout || !completedSagaRemoved)
{
    Console.Error.WriteLine($"SagaReadStoredTimeout={OrderSaga.ReadStoredTimeout} CompletedSagaRemoved={completedSagaRemoved}");
    return 7;
}

Console.WriteLine("SAGA-PERSISTENCE-SUCCESS");

if (outboxEnabled)
{
    if (CountCompletedReceives.Completed != 2 || OutboxCommandHandler.Invocations != 1 || !OutboxConfirmationHandler.Invoked)
    {
        Console.Error.WriteLine($"OutboxReceives={CountCompletedReceives.Completed} OutboxHandlerInvocations={OutboxCommandHandler.Invocations} OutboxConfirmationReceived={OutboxConfirmationHandler.Invoked}");
        return 8;
    }

    Console.WriteLine("OUTBOX-SUCCESS");
}

if (!TransactionalSessionCommandHandler.Invoked || !transactionalSessionDocumentCommitted)
{
    Console.Error.WriteLine($"TransactionalSessionMessageHandled={TransactionalSessionCommandHandler.Invoked} TransactionalSessionDocumentCommitted={transactionalSessionDocumentCommitted}");
    return 9;
}

Console.WriteLine("TRANSACTIONAL-SESSION-SUCCESS");

Console.WriteLine("TRIM-VALIDATION-SUCCESS");
return 0;

static async Task WaitFor(Func<bool> condition, int iterations = 150)
{
    for (var i = 0; i < iterations && !condition(); i++)
    {
        await Task.Delay(100);
    }
}

static bool ContainsStrictModeMessage(Exception exception)
{
    for (var current = exception; current is not null; current = current.InnerException)
    {
        if (current.Message.Contains("strict registered-only message metadata mode"))
        {
            return true;
        }
    }

    return false;
}

[Handler]
public class MyHandler : IHandleMessages<MyCommand>
{
    public static bool Invoked;
    public static bool ReceivedReplacedInstance;

    public Task Handle(MyCommand message, IMessageHandlerContext context)
    {
        Invoked = true;
        ReceivedReplacedInstance = message.SomeValue == "replaced";
        return Task.CompletedTask;
    }
}

public sealed class ReplacesIncomingMessageInstance : IMutateIncomingMessages
{
    public static bool Replaced;

    public Task MutateIncoming(MutateIncomingMessageContext context)
    {
        if (context.Message is MyCommand)
        {
            context.UpdateMessageInstance(new MyCommand { SomeValue = "replaced" });
            Replaced = true;
        }

        return Task.CompletedTask;
    }
}

public sealed class ReplacesOutgoingMessage : IMutateOutgoingMessages
{
    public static bool Replaced;

    public Task MutateOutgoing(MutateOutgoingMessageContext context)
    {
        if (context.OutgoingMessage is OutgoingCommand)
        {
            context.UpdateMessage(new OutgoingCommand { SomeValue = "replaced" });
            Replaced = true;
        }

        return Task.CompletedTask;
    }
}

[Saga]
public class OrderSaga : Saga<OrderSagaData>,
    IAmStartedByMessages<StartOrderCommand>,
    IHandleMessages<HandleOrderCommand>,
    IHandleTimeouts<OrderTimeout>
{
    public static bool Started;
    public static bool Handled;
    public static bool TimedOut;
    public static bool ReadStoredTimeout;

    protected override void ConfigureHowToFindSaga(SagaPropertyMapper<OrderSagaData> mapper)
    {
        mapper.MapSaga(s => s.OrderId)
            .ToMessage<StartOrderCommand>(m => m.OrderId)
            .ToMessage<HandleOrderCommand>(m => m.OrderId);
    }

    public Task Handle(StartOrderCommand message, IMessageHandlerContext context)
    {
        Started = true;
        return RequestTimeout<OrderTimeout>(context, TimeSpan.FromMilliseconds(300));
    }

    public Task Handle(HandleOrderCommand message, IMessageHandlerContext context)
    {
        ReadStoredTimeout = Data.TimeoutReceived;
        MarkAsComplete();
        Handled = true;
        return Task.CompletedTask;
    }

    public Task Timeout(OrderTimeout state, IMessageHandlerContext context)
    {
        Data.TimeoutReceived = true;
        TimedOut = true;
        return Task.CompletedTask;
    }
}

public class OrderSagaData : ContainSagaData
{
    public string OrderId { get; set; } = string.Empty;
    public bool TimeoutReceived { get; set; }
}

[Handler]
public class OutboxCommandHandler : IHandleMessages<OutboxCommand>
{
    public static int Invocations;

    public Task Handle(OutboxCommand message, IMessageHandlerContext context)
    {
        Interlocked.Increment(ref Invocations);
        return context.SendLocal<OutboxConfirmation>(new OutboxConfirmation());
    }
}

[Handler]
public class OutboxConfirmationHandler : IHandleMessages<OutboxConfirmation>
{
    public static bool Invoked;

    public Task Handle(OutboxConfirmation message, IMessageHandlerContext context)
    {
        Invoked = true;
        return Task.CompletedTask;
    }
}

[Handler]
public class TransactionalSessionCommandHandler : IHandleMessages<TransactionalSessionCommand>
{
    public static bool Invoked;

    public Task Handle(TransactionalSessionCommand message, IMessageHandlerContext context)
    {
        Invoked = true;
        return Task.CompletedTask;
    }
}

// Wraps the outbox check, so a receive counts as completed only after the outbox has deduplicated or committed it.
public sealed class CountCompletedReceives : Behavior<ITransportReceiveContext>
{
    public static string? MessageId;
    public static int Completed;

    public override async Task Invoke(ITransportReceiveContext context, Func<Task> next)
    {
        await next();
        if (context.Message.MessageId == MessageId)
        {
            Interlocked.Increment(ref Completed);
        }
    }
}

public class StartOrderCommand : ICommand
{
    public string OrderId { get; set; } = string.Empty;
}

public class HandleOrderCommand : ICommand
{
    public string OrderId { get; set; } = string.Empty;
}

public class OrderTimeout : IMessage;

public class OutboxCommand : ICommand;

public class OutboxConfirmation : ICommand;

public class TransactionalSessionCommand : ICommand;

public class MyCommand : ICommand
{
    public string SomeValue { get; set; } = string.Empty;
}

public class OutgoingCommand : ICommand
{
    public string SomeValue { get; set; } = string.Empty;
}

public class UnregisteredMessage : ICommand
{
    public string SomeValue { get; set; } = string.Empty;
}

public class UnobtrusiveCommand
{
    public string SomeValue { get; set; } = string.Empty;
}

public sealed class TrimmedScenarioFeature : Feature
{
    public const string DiagnosticsSectionName = "TrimmedScenario";

    protected override void Setup(FeatureConfigurationContext context)
    {
        context.AddInstaller<TrimmedScenarioInstaller>();
        context.Pipeline.Register("TrimmedScenarioBehavior", new TrimmedScenarioBehavior(), "Verifies a user-defined behavior under trimming and NativeAOT");
        context.Settings.AddStartupDiagnosticsSection(
            DiagnosticsSectionName,
            new TrimmedScenarioDiagnostics { FeatureConfigured = true },
            TrimmedScenarioJsonContext.Default.TrimmedScenarioDiagnostics);
    }
}

public sealed class TrimmedScenarioInstaller : INeedToInstallSomething
{
    public static bool Invoked;

    public Task Install(string identity, CancellationToken cancellationToken = default)
    {
        Invoked = true;
        return Task.CompletedTask;
    }
}

public sealed class TrimmedScenarioBehavior : Behavior<IOutgoingLogicalMessageContext>
{
    public static bool Invoked;

    public override Task Invoke(IOutgoingLogicalMessageContext context, Func<Task> next)
    {
        Invoked = true;
        return next();
    }
}

public sealed class TrimmedScenarioDiagnostics
{
    public bool FeatureConfigured { get; set; }
}

[JsonSerializable(typeof(MyCommand))]
[JsonSerializable(typeof(OutgoingCommand))]
[JsonSerializable(typeof(UnobtrusiveCommand))]
[JsonSerializable(typeof(UnregisteredMessage))]
[JsonSerializable(typeof(StartOrderCommand))]
[JsonSerializable(typeof(HandleOrderCommand))]
[JsonSerializable(typeof(OrderTimeout))]
[JsonSerializable(typeof(OutboxCommand))]
[JsonSerializable(typeof(OutboxConfirmation))]
[JsonSerializable(typeof(TransactionalSessionCommand))]
public partial class TrimmedEndpointJsonContext : JsonSerializerContext
{
}

[JsonSerializable(typeof(TrimmedScenarioDiagnostics))]
public partial class TrimmedScenarioJsonContext : JsonSerializerContext
{
}