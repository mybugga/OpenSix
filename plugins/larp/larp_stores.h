#pragma once

#include <cstddef>
#include <cstdint>

// Room for added files. The game keeps the files of a kind in a store whose size it reads from its configuration when it
// starts, and stops (a breakpoint in its code) when a file finds its store full. The one for particle dictionaries has
// 240 places, and the game fills 226 itself. Each store gets as many more places as files are added to it, so as much of
// it stays free as without any.
class larp_stores
{
public:
	// Call with MinHook ready, before the game makes its stores.
	static void make_room(uint8_t* image);
	static uint32_t size_of(const void* sizes, uint32_t count, uint32_t name, uint32_t otherwise);

public:
	struct store
	{
		const char* name;
		uint32_t hash;
		uint32_t kind;          // of its files: the last number of their resource records
		uint32_t added;
		long told;
	};

	// 930.048.020: a pool's size by the joaat of its name, and `otherwise` when the configuration has none. The whole function.
	static constexpr size_t k_size_of_rva = 0x050CEF40;
	static constexpr uint8_t k_size_of_code[] = { 0x85, 0xD2, 0x74, 0x2A, 0x41, 0x89, 0xD2, 0x44, 0x89, 0xC0, 0x31, 0xD2, 0x41, 0xF7, 0xF2,
		0x48, 0x8B, 0x04, 0xD1, 0x48, 0x85, 0xC0, 0x74, 0x16, 0x44, 0x39, 0x00, 0x74, 0x06, 0x48, 0x8B, 0x40, 0x08, 0xEB, 0xF0,
		0x8B, 0x40, 0x04, 0x83, 0xF8, 0xFF, 0x74, 0x03, 0x41, 0x89, 0xC1, 0x44, 0x89, 0xC8, 0xC3 };

	static store m_stores[];
	static inline decltype(&size_of) m_size_of = nullptr;
};
