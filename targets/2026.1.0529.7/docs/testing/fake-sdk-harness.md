# Fake SDK and worker harness

Ordinary builds and tests must not require SpatialAnalyzer, a license, a desktop session, or SDK activation. Briosa keeps the SDK behind private interfaces and uses deterministic fakes at three levels.

## Direct SDK adapter tests

Production-adapter tests use an injectable synchronous call surface to verify exact ordering and failure behavior without COM activation. The implemented-operation tests prove:

1. the exact `SetStep` call occurs first;
2. input setters run in MP argument order;
3. `ExecuteStep` precedes `GetMPStepResult`;
4. success requires retrieved result code `2`, or `4` for a partial success; and
5. exact output getters run only after code `2` or `4`.

Reusable codec tests cover scalar, list, identity/reference, and structured value marshaling retained by the worker. Testing an internal codec does not make any MP command public.

## In-process server fakes

Focused operation tests exercise each handwritten command and result mapping directly, including required input presence and valid zero values. Shared `OperationExecutor` and outcome-mapper tests cover MP failure, output retrieval failure, caller deadline, cancellation, result-mapping failure, typed error details, policy, capability discovery, and audit redaction without repeating that infrastructure for every MP command.

The outcome-mapper matrix validates present default-like values, failed retrieval, malformed results, uncertain completion, recovery guidance, and replay guidance independently from SpatialAnalyzer.

## Process-level fake workers

`Briosa.Worker.TestHost` and `Briosa.SmokeWorker` cross the real private named-pipe control boundary. Scenarios include:

- normal execution;
- disconnected or faulted SDK state;
- retry and reconnect;
- delayed execution;
- hung execution, admission closure, and explicit watchdog recovery;
- worker crash;
- malformed responses;
- MP failure; and
- output getter failure.

These tests prove host survival, bounded shutdown, generation changes, queue serialization, cancellation before and after admission, uncertain completion, readiness, identity gating, and cleanup. On this target, `Briosa.SmokeWorker` leaves the connected-SA version unavailable by default (exercising the attestation fallback) and provides `BRIOSA_TEST_WORKER_SCENARIO=runtime-verified-match` and `runtime-verified-mismatch`, which report both identities as runtime-verified (the activated SDK from `Ready` on, and the connected SA after the readiness probe), need no attestation of either kind, and run through the real supervisor; worker and server suites cover the `Make a System String` (`SA Version`) readiness probe, unrecognized-text fallback, and held-back mismatch handling. `Briosa.SmokeWorker` refuses `VerifyExecution` before its first Connect (exiting with code 3 and no reply, as the production worker does while unattached), decides once per attachment (a new Connect starts a new attachment), reports that decision to any later verification request, and refuses `Execute` unless the attachment is armed, for example in `runtime-verified-mismatch`.

Cancellation can stop a caller from entering the queue, abandon a request that the supervisor has not yet claimed so that it never reaches the worker, or stop the caller waiting for a dispatched response. After the supervisor accepts a lifecycle exchange, caller cancellation no longer interrupts it. It does not claim to cancel a synchronous SDK call already in progress. A watchdog or worker loss faults the generation and leaves later calls unadmitted until explicit recovery. Replacement restores availability but does not prove whether the command completed or make replay safe.

## Packaged client boundary

The [standard generated-client smoke workflow](client-smoke.md) starts the
packaged server inert, drives the public lifecycle RPCs with fake application
and worker processes, and crosses the actual loopback HTTP/2 endpoint. The
licensed workflow uses the same public lifecycle and operation contracts for
authorized real-SA paths.

Mutating failure injection, competing-client experiments, hangs, and crashes remain fake-only unless a separate licensed test is explicitly authorized.
