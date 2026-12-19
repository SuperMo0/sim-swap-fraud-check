# Problem types

Errors outside the CAMARA API are [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457)
problem details (`application/problem+json`). Each `type` URI points to a section here.
CAMARA endpoints use the spec's own error codes instead; see the README.

## idempotency-key-missing

**400.** `POST /v1/sim-changes` needs an `Idempotency-Key` header: an
[RFC 9651](https://www.rfc-editor.org/rfc/rfc9651) string of 1 to 255 visible ASCII
characters, for example `"8e03978e-40d5-43e8-bc93-6894a57f9324"`. Send a new key for each
new request and the same key when you retry one. Keys are kept for **24 hours**; after that
a key can be used again.

## idempotency-key-reused

**422.** The key was already used with a different request body. Requests are compared by
their parsed JSON, so whitespace and property order do not matter. Use a new key.

## idempotency-key-in-use

**409.** The first request with this key has not finished yet. Retry shortly; you will get
its response.

## unknown-number

**404.** A `SIM_SWAP` needs an active number. Activate it first with `ACTIVATION` or `PORT_IN`.

## number-already-active

**409.** `ACTIVATION` and `PORT_IN` are for numbers not yet on the network. Use `SIM_SWAP`.

## same-sim

**409.** The number is already on that SIM. Send another `newSimId`, or leave it out to get a new one.

## concurrent-change

**409.** Another request changed the same number at the same moment. Read it and try again.

## unknown-sim-change

**404.** No SIM change has this event id.
