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

## invalid-credentials

**401.** FraudGuard's `POST /api/v1/login`: the phone number or password is wrong. The
response is the same for both, and takes the same time, so it does not tell you which
numbers have accounts. The SIM swap check is not made.

## sim-swap-detected

**403.** The password was right, but this number's SIM changed in the last **24 hours**,
according to the operator's API or to a SIM change event the bank received. Sign-in is refused because the most common cause is SIM swap fraud. The
customer needs another way to prove who they are, such as a branch visit.

## sim-swap-unverifiable

**403.** The operator does not know this number, or cannot answer for it (CAMARA `404` or
`422`). FraudGuard fails closed: no answer means no sign-in.

## sim-swap-check-unavailable

**503.** The operator could not be reached in time, after retries, or its circuit breaker
is open. Sign-in fails closed. Try again after the `Retry-After` seconds.

## too-many-sign-in-attempts

**429.** Too many sign-in attempts from this address. Wait the `Retry-After` seconds.
