# System Design Q2: E-commerce order system

This document is the interview answer. The code is a runnable single-process reference
implementation. Each "service" is a class, and the message broker is an in-memory channel,
but the patterns are the ones you would deploy across real services.

## 1. Requirements

**Functional**
- A customer places an order (cart lines, address, payment method).
- Reserve inventory, take payment, create a shipment, notify the customer.
- Track order status and history. Cancel before shipment, with refund and stock release.

**Non-functional**
- Never oversell stock. Never charge twice. Never lose an order.
- Peak events (big sales) run at 10-50x normal traffic: about 5,000 orders/min at peak.
- Checkout p99 under 500 ms (the slow work happens asynchronously).
- Each service is independently deployable and scalable, and stays available if another service is down.

## 2. Services and data ownership

| Service | Owns | Store (typical) |
|---|---|---|
| Order | Orders, status history, outbox | SQL (strong consistency per order) |
| Inventory | Stock and reservations (with TTL) | SQL / Redis for hot SKUs |
| Payment | Payment intents, refunds | SQL; calls PSP (Stripe/Razorpay) with idempotency keys |
| Shipping | Shipments, tracking | SQL / NoSQL |
| Notification | Templates, delivery logs | Queue + provider APIs |
| Catalog / Search | Products, prices | NoSQL + search index (read-optimised) |

Database per service. No cross-service joins: services communicate through **events** and a few synchronous queries.

## 3. Order lifecycle (state machine)

```
Pending --InventoryReserved--> InventoryReserved --PaymentSucceeded--> Paid --ShipmentCreated--> Shipped --> Delivered
   |                               |                                     |
   |--InventoryFailed--> Cancelled |--PaymentFailed--> (release stock)   |--CustomerCancel--> (refund + release)
                                   |                   Cancelled         |                   Cancelled
```
Transitions are enforced in the aggregate (`Domain/Order.cs`). Illegal moves, such as cancelling a shipped order, throw.

## 4. Distributed transaction: Saga (orchestration)

There is no 2PC across services. A **saga** is a sequence of local transactions, each with a **compensating action**:

| Step | Action | Compensation |
|---|---|---|
| 1 | Reserve inventory | Release reservation |
| 2 | Authorise/charge payment | Refund |
| 3 | Create shipment | Cancel shipment |

- **Orchestration** (implemented here, `Saga/OrderFulfillmentSaga.cs`): one coordinator reacts to events and sends the next command. The flow is easy to follow, and the saga state is explicit.
- **Choreography**: each service reacts to the others' events. Coupling is looser, but the flow is harder to see. Fine for 2-3 steps.

## 5. Reliability patterns

| Problem | Pattern | Where |
|---|---|---|
| Client retries POST /orders after a timeout, and we create a duplicate order and charge | **Idempotency-Key** header: store the key, a request hash and the response, then replay | `Idempotency/` |
| Order is saved to the DB but the broker is down, so the event is lost ("dual write") | **Transactional outbox**: write the order and its outbox row in ONE DB transaction; a relay publishes later | `Persistence/`, `Outbox/` |
| Broker delivers at-least-once, so a consumer processes an event twice | **Idempotent consumer / inbox**: remember processed message ids | `Saga/OrderFulfillmentSaga.cs` |
| Two requests update the same order concurrently | **Optimistic concurrency** (version / rowversion check) | `Persistence/OrderStore.cs` |
| Stock oversold during a flash sale | Atomic conditional decrement (`UPDATE ... SET qty = qty - @n WHERE qty >= @n`), plus reservations with TTL | `Services/InventoryService.cs` |
| Payment provider is slow or down | Timeouts, retries with backoff, circuit breaker (see the WebApi Polly sample); saga marks the order PaymentFailed and compensates | `Services/PaymentService.cs` |
| Poison messages | Retry with backoff, then dead-letter queue and alerting | (talking point) |

## 6. High-level architecture

```
Client -> API Gateway (auth, rate limit) -> Order API --(SQL tx: order + outbox)--> Order DB
                                               |                                   |
                                               |                            Outbox relay
                                               v                                   v
                                         Read model / cache            Message broker (Kafka / Service Bus)
                                                                          |      |       |        |
                                                                     Inventory Payment Shipping Notification
```
- **Synchronous** calls only where the user must wait: price and stock check at checkout.
- **Asynchronous** for everything else. Checkout returns `202 Accepted` with the order id, and the client polls or gets pushed updates (SignalR/webhooks).
- **CQRS read model**: order history and status come from a denormalised view updated by events.

## 7. Scaling notes

- Partition orders by `orderId` (or `customerId`) and Kafka topics by `orderId`, so all events of one order stay ordered.
- Hot SKUs in a flash sale: keep inventory counters in Redis (Lua script for an atomic decrement), queue-based admission ("virtual waiting room") and reservation TTLs.
- Use idempotency keys end to end: client to Order API, and Payment service to PSP.
- Observability: one trace id across the saga, plus metrics for saga duration, compensation rate, outbox lag and DLQ depth.

## 8. Try it

```
POST /api/orders   (header Idempotency-Key: <guid>)  -> 202 + order id
GET  /api/orders/{id}                                -> status + history timeline
POST /api/orders/{id}/cancel
GET  /api/inventory
```
Use `paymentMethod: "card-declined"` to trigger the payment-failure compensation path.
Order more units than are in stock to trigger the inventory-failure path.
