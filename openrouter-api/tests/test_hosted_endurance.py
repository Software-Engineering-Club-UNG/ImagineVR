"""Smoke and fault-detection tests for the hosted endurance harness (#317)."""

from __future__ import annotations

from hosted_endurance import JUDGED, MOST_GROWTH, run


def test_endurance_cycle_passes_and_does_not_claim_30min_qualification():
    result = run(duration_seconds=0.0)
    assert result["generations"] >= 3
    assert result["reconnects"] >= 2
    assert result["late_save_rejected"] is True
    assert result["watch_revoked_and_stale_rejected"] is True
    assert result["feedback_markers"] == 1
    assert result["export_verified"] is True
    assert result["restarted"] is True
    assert result["divergences"] == []
    assert result["qualified_30min"] is False


def test_endurance_detects_duplicate_reward():
    result = run(duration_seconds=0.0, inject="duplicate_reward")
    assert any(d["step"] == "warmup_score" for d in result["divergences"])


def test_endurance_detects_missing_checkpoint():
    result = run(duration_seconds=0.0, inject="missing_checkpoint")
    assert any(d["step"] == "checkpoint_b" for d in result["divergences"])


def test_endurance_runs_periodic_soak_rounds():
    result = run(duration_seconds=1.5, cycle_every=0.1)
    assert result["soak_rounds"] >= 1
    assert result["generations"] >= 4
    assert result["reconnects"] >= 3
    assert len(result["cycle_samples"]) == result["soak_rounds"]
    assert result["divergences"] == []
    assert result["qualified_30min"] is False


def test_endurance_holds_its_memory_over_many_rounds():
    """Fails if the harness keeps what is over: every dropped line kept its TLS buffer, 300 kB a round (#317)."""
    result = run(duration_seconds=8.0, cycle_every=0.1)
    assert result["soak_rounds"] >= JUDGED
    assert result["divergences"] == []
    assert result["memory_growth_per_round_bytes"] <= MOST_GROWTH
    assert result["commits"] > result["soak_rounds"] and result["actions"] == 2 * result["soak_rounds"]


def test_endurance_detects_memory_growth():
    result = run(duration_seconds=8.0, cycle_every=0.1, inject="leak")
    assert any(d["step"] == "memory_growth" for d in result["divergences"])
