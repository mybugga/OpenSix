// The sizes of the game's stores. Each store ("PtFxAssetStore", ...) asks for its number of places by the joaat of its
// name, in the table of pool sizes the game read from its configuration, and is made to that size with everything that
// goes by it: its places, the table of their names, and the streaming engine's lists, which have a place for each one of
// every store. So a larger answer is all it takes, and a file that fits in the game's own size lies where it always did.
#include "larp_stores.h"

#include <windows.h>

#include <MinHook.h>

#include <cstring>

#include "../opensix_asi/mods_redirect.h"
#include "larp_addons.h"
#include "larp_keeper.h"
#include "larp_natives.h"

namespace
{
constexpr larp_stores::store store_of(const char* name, uint32_t kind) {
	return { name, Joaat(name), kind, 0, 0 };
}
} // namespace

// Those OpenSix adds files to. It takes a plugin that names PtFxAssetStore for one that makes room (ModsFolder).
constinit larp_stores::store larp_stores::m_stores[] = {
	store_of("DrawableStore", 2),
	store_of("FragmentStore", 3),
	store_of("DwdStore", 4),
	store_of("TxdStore", 5),
	store_of("MetaDataStore", 11),
	store_of("ClipStore", 67),
	store_of("PtFxAssetStore", 72),
	store_of("MapTypesStore", 74),
	store_of("AnimStore", 78),
	store_of("KitMetaDataStore", 113),
};

void larp_stores::make_room(uint8_t* image) {
	bool needed = false;
	for (store& s : m_stores) {
		s.added = AddedFiles(s.kind);
		needed |= s.added != 0;
	}
	if (!needed) return;

	uint8_t* target = image + k_size_of_rva;
	if (std::memcmp(target, k_size_of_code, sizeof(k_size_of_code)) != 0) {
		ModsLogLine(L"Stores: the lookup of their sizes does not match this game build; they keep the game's own");
		return;
	}
	if (MH_CreateHook(target, reinterpret_cast<LPVOID>(&size_of), reinterpret_cast<LPVOID*>(&m_size_of)) != MH_OK || larp_keeper::enable(target) != MH_OK)
		ModsLogLine(L"Stores: could not hook the lookup of their sizes; they keep the game's own");
}

uint32_t larp_stores::size_of(const void* sizes, uint32_t count, uint32_t name, uint32_t otherwise) {
	uint32_t size = m_size_of(sizes, count, name, otherwise);
	for (store& s : m_stores) {
		if (s.hash != name || s.added == 0) continue;
		if (InterlockedExchange(&s.told, 1) == 0)
			ModsLogLine(L"Stores: %hs gets %u places instead of %u, for the added files", s.name, size + s.added, size);
		return size + s.added;
	}
	return size;
}
