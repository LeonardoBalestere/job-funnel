# Live boards

Funnel tells the open boards of a tenant when a posting enters its funnel as a new Opportunity,
so the owner sees the search's results arrive without reloading (phase 4, issue #76).

## Connecting

- Hub: `wss://<api host>/v1/live`, SignalR's JSON protocol, **WebSockets only**. The client must
  skip negotiation (`skipNegotiation: true`, `transport: HttpTransportType.WebSockets`): the hub
  offers no other transport, and negotiation is a POST, which the read-only demonstration refuses.
- The owner sends the same Cognito access token as the REST API, as `access_token` in the query
  string (`accessTokenFactory` in the JavaScript client does this). A board with no token hears the
  demonstration tenant. A token that is not valid gets 401, and a valid token of anyone but the
  owner gets 403, as on the REST API.
- One pod serves every board and there is no backplane. When the pod is replaced the connection
  drops; the client reconnects (`withAutomaticReconnect()`) and reloads the list, since messages
  sent while it was away are not replayed.

## Messages

The hub takes no calls; it sends one message.

`OpportunityCreated`, with one argument:

```json
{ "opportunityId": "0194…", "postingId": "6765…" }
```

It is sent after the Opportunity is committed, once per Opportunity: a redelivered
`PostingCataloged`, or one for a posting already in the funnel, sends nothing. The board reloads
`GET /v1/opportunities` rather than building the item from the message, so what it shows is always
what the list returns. Delivery is best effort: a board that misses a message is current again at
its next reload.
