#pragma once

#include <windows.h>

#include <MinHook.h>

#include <cstddef>
#include <cstdint>

// Keeps OpenSix's changes to the game's code in place while the game starts. Tequila 1.1.0 copies the game's code, works on
// the copy for about a second and writes the pages it changed back. What OpenSix changed in that second was gone without a
// word: the log said "hooked", the game never registered the added files, and addon clothes and weapons were missing. So
// every change is looked at again for some minutes, and made again where the bytes from before it are back. Bytes that
// are neither (somebody else's hook) are left alone.
class larp_keeper
{
public:
	// MH_EnableHook for a hook in the game's code, kept from then on.
	static MH_STATUS enable(void* target);
	// Keeps a change already made: the bytes at `at` are its own, `before` are those it replaced.
	static void keep(uint8_t* at, const uint8_t* before, size_t size);
	// Call before removing a hook: its old bytes come back for good.
	static void forget(const void* at);

private:
	// The change within the aligned 8 bytes it lies in, which are exchanged in one piece: other threads may be running them.
	struct change
	{
		volatile LONG64* block;
		uint64_t mask, before, after;
		const void* at;
	};

	static DWORD WINAPI worker(LPVOID);
	static int restore();
	static bool restore(const change& c);

private:
	static constexpr size_t k_hook_bytes = 5;        // MinHook's jump
	static constexpr ULONGLONG k_watch_ms = 5 * 60 * 1000;
	static constexpr DWORD k_pause_ms = 5;
	static constexpr LONG k_most = 1024;

	static inline SRWLOCK m_lock = SRWLOCK_INIT;
	static inline change m_changes[k_most]{};
	static inline LONG m_count = 0;
	static inline bool m_started = false;
};
