// =====================================================================================
// System Design Q2 - E-commerce order system. Read DESIGN.md first.
// Order API + transactional outbox + message bus + orchestrated saga, in one process.
// =====================================================================================

using SystemDesign.ECommerceOrders.Endpoints;
using SystemDesign.ECommerceOrders.Idempotency;
using SystemDesign.ECommerceOrders.Messaging;
using SystemDesign.ECommerceOrders.Outbox;
using SystemDesign.ECommerceOrders.Persistence;
using SystemDesign.ECommerceOrders.Saga;
using SystemDesign.ECommerceOrders.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<OrderStore>();
builder.Services.AddSingleton<IdempotencyStore>();

builder.Services.AddSingleton<InMemoryMessageBus>();
builder.Services.AddSingleton<IMessageBus>(sp => sp.GetRequiredService<InMemoryMessageBus>());

builder.Services.AddSingleton<InventoryService>();
builder.Services.AddSingleton<PaymentService>();
builder.Services.AddSingleton<ShippingService>();
builder.Services.AddSingleton<SagaMetrics>();

builder.Services.AddHostedService<OutboxDispatcher>();     // outbox relay
builder.Services.AddHostedService<OrderFulfillmentSaga>(); // saga orchestrator

builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/", () => Results.Ok(new { service = "E-commerce order system (System Design Q2)", design = "See DESIGN.md" }));
app.MapOrderEndpoints();

app.Run();
