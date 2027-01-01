#include "larp_keeper.h"

#include <cstring>

#include "../opensix_asi/mods_redirect.h"

MH_STATUS larp_keeper::enable(void* target) {
	uint8_t before[k_hook_bytes];
	std::memcpy(before, target, sizeof(before));
	MH_STATUS status = MH_EnableHook(target);
	if (status == MH_OK) keep(static_cast<uint8_t*>(target), before, sizeof(before));
	return status;
}

void larp_keeper::keep(uint8_t* at, const uint8_t* before, size_t size) {
	size_t offset = reinterpret_cast<uintptr_t>(at) & 7;
	if (offset + size > 8) {
		ModsLogLine(L"Keeper: the change at %p is not kept (it crosses 8 bytes)", at);
		return;
	}
	change c{ reinterpret_cast<volatile LONG64*>(at - offset), 0, 0, 0, at };
	std::memset(reinterpret_cast<uint8_t*>(&c.mask) + offset, 0xFF, size);
	std::memcpy(reinterpret_cast<uint8_t*>(&c.before) + offset, before, size);
	std::memcpy(reinterpret_cast<uint8_t*>(&c.after) + offset, at, size);
	if (c.before == c.after) return;

	AcquireSRWLockExclusive(&m_lock);
	bool fits = m_count < k_most;
	if (fits) {
		m_changes[m_count] = c;
		m_count++;
	}
	bool start = fits && !m_started;
	m_started |= start;
	ReleaseSRWLockExclusive(&m_lock);

	if (!fits) ModsLogLine(L"Keeper: no room to keep the change at %p", at);
	if (!start) return;
	if (HANDLE thread = CreateThread(nullptr, 0, worker, nullptr, 0, nullptr)) CloseHandle(thread);
	else ModsLogLine(L"Keeper: its thread did not start (error %lu); undone changes stay undone", GetLastError());
}

void larp_keeper::forget(const void* at) {
	AcquireSRWLockExclusive(&m_lock);
	for (LONG i = 0; i < m_count; i++)
		if (m_changes[i].at == at) m_changes[i].after = m_changes[i].before;
	ReleaseSRWLockExclusive(&m_lock);
}

DWORD WINAPI larp_keeper::worker(LPVOID) {
	ULONGLONG end = GetTickCount64() + k_watch_ms;
	while (GetTickCount64() < end) {
		if (int restored = restore())
			ModsLogLine(L"Keeper: %d of %ld changes to the game's code had been undone and were made again", restored, m_count);
		Sleep(k_pause_ms);
	}
	return 0;
}

int larp_keeper::restore() {
	AcquireSRWLockShared(&m_lock);
	int restored = 0;
	for (LONG i = 0; i < m_count; i++)
		restored += restore(m_changes[i]);
	ReleaseSRWLockShared(&m_lock);
	return restored;
}

// Whoever wrote the old bytes back may still be busy with the page. So it stays writable: taking that away again could stop
// them in the middle of their copy. And should they take it away from us, the next look tries again.
bool larp_keeper::restore(const change& c) {
	__try {
		LONG64 now = *c.block;
		if ((now & c.mask) != c.before || c.before == c.after) return false;
		DWORD old = 0;
		if (!VirtualProtect(const_cast<LONG64*>(c.block), 8, PAGE_EXECUTE_READWRITE, &old)) return false;
		LONG64 wanted = static_cast<LONG64>((now & ~c.mask) | c.after);
		if (InterlockedCompareExchange64(c.block, wanted, now) != now) return false;
		FlushInstructionCache(GetCurrentProcess(), const_cast<LONG64*>(c.block), 8);
		return true;
	}
	__except (EXCEPTION_EXECUTE_HANDLER) {
		return false;
	}
}
