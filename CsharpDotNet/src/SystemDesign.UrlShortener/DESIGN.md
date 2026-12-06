# System Design Q1: URL shortener (like bit.ly)

This document is the interview answer. The code in this project is a runnable, single-node
reference implementation of the core components, with in-memory stand-ins for the distributed pieces.

## 1. Requirements

**Functional**
- Shorten a long URL to a short code, e.g. `https://sho.rt/aZ3k9Qx`.
- Redirect a short code to the original URL.
- Optional custom alias (`/diwali-sale`) and optional expiry.
- Click analytics: totals, clicks per day, top referrers.
- Delete a link (owner or abuse team).

**Non-functional**
- Very read-heavy: about 100 reads per write.
- Redirect latency p99 under 50 ms, globally.
- High availability for redirects (99.99%). Writes can tolerate slightly lower availability.
- Short codes must be unique, hard to guess or enumerate, and never reused.
- Durable: a link must keep working for years.

## 2. Capacity estimates

| Item | Estimate |
|---|---|
| New URLs | 100 M / month, about 40 writes/s on average, 400/s peak |
| Redirects | 10 B / month, about 4,000 reads/s on average, 40,000/s peak |
| Record size | about 500 bytes (code, URL, owner, timestamps) |
| Storage over 5 years | 6 B URLs x 500 B, about 3 TB (plus replicas) |
| Code space | Base62 with 7 chars gives 62^7, about 3.5 trillion codes: enough for centuries at this rate |
| Cache | The 20% of links that are hot serve about 80% of traffic. Caching a day's hot set takes a few tens of GB of Redis. |

## 3. API

```
POST   /api/urls              { longUrl, customAlias?, expiresInDays? } -> 201 { code, shortUrl, ... }
GET    /{code}                -> 302 Location: longUrl  (404 unknown, 410 expired)
GET    /api/urls/{code}       -> metadata
GET    /api/urls/{code}/stats -> click analytics
DELETE /api/urls/{code}       -> 204
```

**301 or 302?** A 301 is cached by browsers, which means less load but no analytics after the first click and no way to change the target. A 302 (the default here) sends every click through us, so analytics are accurate. The status code is configurable.

## 4. Generating short codes (the core of the interview)

| Approach | Pros | Cons |
|---|---|---|
| Hash the URL (MD5/SHA-256) and take 7 chars | Stateless, same URL gives the same code | Collisions need a check-and-retry loop; codes are predictable |
| Random 7 chars | Simple | Collision probability grows with volume (birthday paradox), so every insert needs a uniqueness check |
| **Counter with range allocation and Base62** (default here) | No collisions, 7 chars, no DB check on the hot path | Needs a coordinator (DB sequence, ZooKeeper, Redis INCRBY) to lease ranges |
| **Snowflake ID and Base62** (alternative here) | Fully decentralised (timestamp, worker, sequence), time-ordered | 11-char codes; needs unique worker ids and clocks that don't jump backwards |
| Pre-generated key service (KGS) | Keys are ready in advance, instant | An extra service to run; keys must be marked used atomically |

**Range allocation.** Each app instance leases a block of, say, 1,000 ids from a central counter (`UPDATE counters SET next = next + 1000 RETURNING next`). It then hands out ids from memory. If an instance crashes, at most one block is lost, which is acceptable.

**Non-guessable codes.** Sequential ids give sequential codes, which can be enumerated. We apply a bijective scramble, `(id x P) mod 62^7` with P coprime to 62, so neighbouring ids map to unrelated codes while staying collision-free. Both strategies are implemented in `IdGeneration/`.

## 5. Data model and storage

```
short_urls(code PK, long_url, long_url_hash, owner_id, created_at, expires_at, is_custom_alias)
index on (long_url_hash, owner_id)  -- optional de-duplication of repeated shortenings
```
- The access pattern is a key-value lookup by `code`. A NoSQL store fits well: DynamoDB, Cassandra or Cosmos DB, partitioned by `code`. A sharded relational DB also works.
- Custom aliases share the same table. Insert with a conditional put (`attribute_not_exists`) to guarantee uniqueness.
- Expiry uses a TTL attribute in the store and a check at read time (returns 410).

## 6. High-level architecture

```
Client -> CDN/edge (optional 301 cache) -> Load balancer -> Stateless API instances
                                                     |-> Redis cache (code -> URL, LRU)
                                                     |-> KV database (replicated, multi-region)
                                                     |-> Counter / range coordinator
                                                     '-> Click queue (Kafka / Event Hubs) -> Analytics workers -> OLAP store
```
- **Read path:** cache, then DB on a miss, then populate the cache. Misses are cached briefly too ("negative caching"), so bots probing random codes can't hammer the DB (cache penetration).
- **Analytics** are asynchronous. The redirect only enqueues an event (fire-and-forget into a bounded buffer), and workers aggregate in batches. Losing a few click events under extreme load beats slowing redirects.

## 7. Scaling and reliability

- API instances are stateless and scale horizontally. Use multi-region active-active for redirects.
- Shard the DB by a hash of `code`. Use read replicas for the redirect path.
- For hot keys (a viral link), keep a local in-process cache in front of Redis.
- Rate-limit link creation per user/IP. Check URLs against Safe Browsing and a block list to stop phishing and malware abuse.
- Monitor redirect latency, cache hit ratio, 404 rate (enumeration attempts) and queue lag.

## 8. What this code demonstrates

| Component | File |
|---|---|
| Base62 encoding | `ShortCodeEncoding/Base62Encoder.cs` |
| Range-allocating counter with a scramble, and Snowflake | `IdGeneration/` |
| Repository, plus a cache decorator with negative caching | `Storage/` |
| URL validation, custom alias, expiry, de-duplication | `Services/UrlShorteningService.cs` |
| Async click analytics (Channel + BackgroundService batching) | `Analytics/ClickAnalytics.cs` |
| Endpoints, 302/410 handling, rate-limited creation | `Endpoints/UrlShortenerEndpoints.cs` |
