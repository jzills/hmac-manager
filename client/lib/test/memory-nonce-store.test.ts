import { assert, test, vi } from "vitest";
import MemoryNonceStore from "../src/caching/memory-nonce-store";
import NonceStore, { claimNonce } from "../src/caching/nonce-store";

const nonce = (suffix: string) => `00000000-0000-0000-0000-${suffix.padStart(12, "0")}`;

test("MemoryNonceStore_Evicts_Lapsed_Entries_On_Write", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    try {
        const start = new Date("2026-01-01T00:00:00Z");
        vi.setSystemTime(start);
        const store = new MemoryNonceStore();
        for (let index = 0; index < 5; index++) {
            await store.tryAdd(nonce(index.toString()), start, 30);
        }

        assert.equal(store.size, 5);

        vi.setSystemTime(start.getTime() + 31_000);
        await store.tryAdd(nonce("live"), new Date(), 30);

        // The lapsed entries are gone and only the live one remains — without this the store
        // grows for as long as the process runs.
        assert.equal(store.size, 1);
    } finally {
        vi.useRealTimers();
    }
});

test("MemoryNonceStore_Keeps_Entries_That_Are_Still_Live", async () => {
    const store = new MemoryNonceStore();
    await store.tryAdd(nonce("1"), new Date(), 30);
    await store.tryAdd(nonce("2"), new Date(), 30);

    assert.equal(store.size, 2);
    assert.isFalse(await store.tryAdd(nonce("1"), new Date(), 30));
    assert.isFalse(await store.tryAdd(nonce("2"), new Date(), 30));
});

test("MemoryNonceStore_TryAdd_Is_True_Then_False", async () => {
    const store = new MemoryNonceStore();

    assert.isTrue(await store.tryAdd(nonce("1"), new Date(), 30));
    assert.isFalse(await store.tryAdd(nonce("1"), new Date(), 30));
});

test("MemoryNonceStore_TryAdd_Accepts_A_Nonce_Whose_Entry_Has_Expired", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    try {
        const start = new Date("2026-01-01T00:00:00Z");
        vi.setSystemTime(start);
        const store = new MemoryNonceStore();
        await store.tryAdd(nonce("1"), start, 30);

        vi.setSystemTime(start.getTime() + 31_000);
        assert.isTrue(await store.tryAdd(nonce("1"), new Date(), 30));
        assert.isFalse(await store.tryAdd(nonce("1"), new Date(), 30));
    } finally {
        vi.useRealTimers();
    }
});

test("ClaimNonce_Claims_A_Nonce_On_First_Use_And_Rejects_The_Second", async () => {
    const store = new MemoryNonceStore();

    assert.equal(await claimNonce(store, nonce("1"), new Date(), 30), "claimed");
    assert.equal(await claimNonce(store, nonce("1"), new Date(), 30), "replayed");
});

test("ClaimNonce_Treats_Distinct_Nonces_Independently", async () => {
    const store = new MemoryNonceStore();

    assert.equal(await claimNonce(store, nonce("1"), new Date(), 30), "claimed");
    assert.equal(await claimNonce(store, nonce("2"), new Date(), 30), "claimed");
});

test("MemoryNonceStore_TryAdd_Holds_A_Nonce_For_The_Window_It_Is_Given", async () => {
    const store = new MemoryNonceStore();
    const signed = new Date(Date.now() - 40_000);

    assert.isTrue(await store.tryAdd(nonce("1"), signed, 60));
    assert.isFalse(await store.tryAdd(nonce("1"), signed, 60));
});

test("MemoryNonceStore_TryAdd_Refuses_A_Nonce_Whose_Window_Has_Closed", async () => {
    const store = new MemoryNonceStore();

    assert.isFalse(await store.tryAdd(nonce("1"), new Date(Date.now() - 31_000), 30));
    assert.equal(store.size, 0);
});

test("MemoryNonceStore_TryAdd_Moves_A_Reclaimed_Nonce_To_The_End", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    try {
        const start = new Date("2026-01-01T00:00:00Z");
        vi.setSystemTime(start);
        const store = new MemoryNonceStore();
        const keys = () => [...(store as unknown as { entries: Map<string, number> }).entries.keys()];

        await store.tryAdd(nonce("a"), start, 60);
        await store.tryAdd(nonce("lapsed"), start, 10);
        await store.tryAdd(nonce("b"), start, 60);

        // "lapsed" has expired but sits behind a live entry, so no sweep has reached it.
        vi.setSystemTime(start.getTime() + 20_000);
        assert.isTrue(await store.tryAdd(nonce("lapsed"), new Date(), 10));

        // Left in place, its new, later expiry would sit ahead of "b" in the order.
        assert.deepEqual(keys(), [nonce("a"), nonce("b"), nonce("lapsed")]);
    } finally {
        vi.useRealTimers();
    }
});

test("ClaimNonce_Passes_The_Policy_Window_To_TryAdd", async () => {
    const tryAdd = vi.fn(async () => true);
    const store: NonceStore = { tryAdd };
    const signed = new Date();

    assert.equal(await claimNonce(store, nonce("1"), signed, 42), "claimed");
    assert.deepEqual(tryAdd.mock.calls, [[nonce("1"), signed, 42]]);
});

test("ClaimNonce_Reports_A_Lapsed_Nonce_As_Expired_Without_Touching_The_Store", async () => {
    const store = { tryAdd: vi.fn(async () => true) };
    const lapsed = new Date(Date.now() - 31_000);

    assert.equal(await claimNonce(store, nonce("1"), lapsed, 30), "expired");
    assert.equal(store.tryAdd.mock.calls.length, 0);
});
