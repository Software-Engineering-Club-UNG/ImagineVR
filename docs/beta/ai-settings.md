# Configure speech, generation and spending on the Mac

**Design specification · Evidence and review rules in [the register](FRESHNESS.md).**

Use this contract for [Beta 1](https://github.com/Software-Engineering-Club-UNG/ImagineVR/issues/294), especially #276 and #282. The host owner should need one OpenRouter key. A wearer should be able to play the local workshop and troubleshoot pairing without buying a turn.

## First launch and readiness

1. Explain the data path before key entry. Push-to-talk audio travels to the paired Mac for local recognition. Building sends the resulting text and relevant world context to the provider. Feedback, setup and microphone tests must never invoke a generation.
2. Offer **Use for this session** and **Remember on this Mac**. Store saved keys in [macOS Keychain](https://developer.apple.com/documentation/security/using-the-keychain-to-manage-user-secrets). Provide Replace and Forget. On a locked or unavailable keychain, prompt for temporary use. Never write a fallback credentials file.
3. Check the key against [OpenRouter's current-key endpoint](https://openrouter.ai/docs/api_reference/limits) with the normal user key. Record the result category only. Label the remaining amount as that key's budget. Account credit is a separate figure. Do not request a management key.
4. Show readiness for **Local service**, **Speech**, **Generation** and **Headset** independently. Allow cached speech and local play when the provider is unreachable. Display “Key accepted · model selected” until a genuine generation succeeds. A listening socket cannot establish model availability.
5. Prepare the English `base.en` model with local CPU faster-whisper. Show the source, size, progress and cancel option before downloading missing files. Verify the staged model by loading it and processing a disposable, known speech fixture. Retain the last good copy on interruption. Repeat from cache without internet. Never silently enable cloud transcription.

**Integration trap.** At the reference revision, [startup and health](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/main.py#L135-L190) enforce production requirements, load the model during startup and report configured capabilities. Keep setup available independently of that startup. Do not relax production authentication to offer offline setup. Check [Whisper initialization](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/stt.py#L89-L125) when changing model directories or worker concurrency.

## Model selection and changes during play

Use the [models catalog](https://openrouter.ai/docs/api/api-reference/models/list-all-models-and-their-properties) to populate a searchable selector. Require interactive text input and output for the builder. Exclude batch-only and incompatible modalities. Compare required prompt and output capacity with available model limits. Show the model ID, price units, context size and last refresh time. Keep a previous valid catalog if a refresh fails and label it stale. A public listing alone cannot guarantee access with a particular key.

Recommend `anthropic/claude-haiku-5.5` only if available and compatible. Otherwise show compatible alternatives and require selection before dispatch. Preserve a retired or inaccessible selection visibly until the owner chooses a replacement. Never substitute a more expensive provider automatically.

| Control | Proposed initial behavior |
|---|---|
| Main builder | Selected model drives the director and ordinary edits |
| Asset modeling | Inherit main unless explicitly overridden |
| Detail, gameplay and repair | One shared pass-model override |
| NPC replies | Independent override, initially inherited |
| Fast | Use the lightweight sketch path for new builds. Skip optional detail calls. |
| Balanced, default | Depth 2 with up to four detailed assets and two worked examples |
| Quality | Retain depth 2. Permit up to six detailed assets when remaining time and spending allowances permit. |
| Optional services | Reasoning, external voice synthesis and generated pictures off. No preset silently enables them. |

**Settings boundary.** Save validated preferences as a new revision. Each logical turn takes one immutable snapshot at dispatch, including its inherited selections, prices, limits and preset. Retries and concurrent passes keep the same revision. Show “Applies to next request” for an edit during a turn. Forgetting a key immediately blocks new provider work and clears pending authorizations. Already dispatched calls may still incur cost.

The [baseline configuration](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/config.py#L82-L118) reads process settings at import and derives output allowances from the craft count. Preserve explicit bounds across presets. Depth 3 requires image generation. Avoid changing shared module settings under concurrent requests.

## What to count and when to stop

Group provider attempts by session, logical request, role and attempt number. Count a usage record only once. Show a turn total, running session total, pending reservations and count of unpriced calls. Distinguish provider-reported dollars, catalog calculations, estimates and unknowns. Keep authoritative billing information separate from application estimates.

For [per-token catalog prices](https://openrouter.ai/pricing/), multiply by 1,000,000 once to obtain the ledger's USD per million tokens. Retain precision until display. For example, synthetic prices of $0.000002 per input and $0.000008 per output become $2 and $8 per million. With 1,000 uncached input and 250 output tokens the calculated total is $0.004. Deduct cached tokens from uncached input before applying a supported cache rate. Preserve actual zero prices. Treat absent, negative or invalid prices as unknown. Account for applicable request, modality and tier fees separately.

An optional session ceiling defaults to off. When enabled, reserve a conservative upper bound atomically for **every** billable dispatch, including core calls, retries, NPCs and fan-out. Block unknown or unbounded charges with an explanation. Reconcile against final evidence, retaining unresolved exposure after cancellation or transport loss. Distinguish an application ceiling from a provider-side limit. [Ledger.open](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/budget.py#L148-L202) exempts core work from optional limits, so it cannot alone enforce this promise.

## Failure tests with scripted providers

| Condition | Expected result |
|---|---|
| Invalid credential, denied policy, unavailable model | Offer the specific correction. No automatic repeated provider call. |
| Credit or rate limit | Distinguish quota from short-term throttling using sanitized metadata and retry guidance. No immediate retry loop. |
| Host explicitly rejects a forgotten session before dispatch | Restore once under the original logical request ID. Confirm one paid pipeline at most. |
| Lost acknowledgment, malformed first line, stream interrupted after placement | Preserve accepted work. Report uncertain cost and partial completion. No blind replay. |
| Concurrent asset requests compete for the last allowance | Only admissible reservations succeed. Duplicate usage cannot double the total. |
| Change model halfway through a build | All child requests retain the initial model selection. The next turn uses the new revision. |
| Export with research mode on and off | Synthetic key markers never appear in either archive, logs, crash output or process arguments. |

Review [provider parsing](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/llm.py#L112-L159) alongside [retry decisions](https://github.com/Software-Engineering-Club-UNG/ImagineVR/blob/315911616975448b34f01fcd986d313457c305b9/openrouter-api/imagine/turn.py#L187-L214). The absence of a valid statement cannot establish that a request was never billed. Attach dispatch counts, sanitized outcomes and cost arithmetic to the release evidence. Never use a tester's real key for automation.
