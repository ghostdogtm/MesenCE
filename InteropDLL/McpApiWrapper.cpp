#include "Common.h"
#include "Core/Shared/Emulator.h"
#include "Core/Shared/Interfaces/IConsole.h"
#include "Core/Shared/Interfaces/IInputProvider.h"
#include "Core/Shared/SaveStateManager.h"
#include "Core/Shared/EventType.h"
#include "Core/Shared/BaseControlDevice.h"
#include "Core/Shared/BaseControlManager.h"
#include "Core/Shared/IControllerHub.h"
#include "Core/Debugger/DebugTypes.h"
#include "Core/Debugger/DebugUtilities.h"
#include "Core/NES/NesConsole.h"
#include "Core/NES/NesCpu.h"
#include "Core/NES/BaseNesPpu.h"
#include "Core/NES/Input/FcLinkCable.h"
#include <algorithm>
#include <map>
#include <mutex>
#include <sstream>

extern unique_ptr<Emulator> _emu;

//Helpers for the MCP server (UI/Mcp) that work without starting the debugger:
//the debugger roughly halves emulation speed, so plain "play the game" calls (input, RAM peek/poke) avoid it.

namespace
{
	//Button names (as returned by GetKeyNameAssociations) that each DebugControllerState field maps to, in priority order.
	//Mirrors the per-console mappings in the debuggers' ProcessInputOverrides (e.g. PCE: A = I, Start = Run; SMS: A = "two").
	struct ButtonMapping
	{
		bool DebugControllerState::* Field;
		const char* Names[4];
	};

	const ButtonMapping _buttonMappings[] = {
		{ &DebugControllerState::A, { "a", "two", "i", "clear" } },
		{ &DebugControllerState::B, { "b", "one", "ii", "circle" } },
		{ &DebugControllerState::X, { "x" } },
		{ &DebugControllerState::Y, { "y" } },
		{ &DebugControllerState::L, { "l", "left2" } },
		{ &DebugControllerState::R, { "r", "right2" } },
		{ &DebugControllerState::U, { "up2" } },
		{ &DebugControllerState::D, { "down2", "pass" } },
		{ &DebugControllerState::Up, { "up" } },
		{ &DebugControllerState::Down, { "down" } },
		{ &DebugControllerState::Left, { "left" } },
		{ &DebugControllerState::Right, { "right" } },
		{ &DebugControllerState::Select, { "select", "sound", "esc" } },
		{ &DebugControllerState::Start, { "start", "run", "pause", "view" } },
	};

	class McpInputProvider final : public IInputProvider
	{
	private:
		std::mutex _lock;
		DebugControllerState _state[8] = {};

		static void Apply(BaseControlDevice* device, const DebugControllerState& state)
		{
			vector<DeviceButtonName> buttons = device->GetKeyNameAssociations();
			for(const ButtonMapping& mapping : _buttonMappings) {
				for(const char* name : mapping.Names) {
					if(!name) {
						break;
					}
					auto it = std::find_if(buttons.begin(), buttons.end(), [=](const DeviceButtonName& b) { return !b.IsNumeric && b.Name == name; });
					if(it != buttons.end()) {
						device->SetBitValue((uint8_t)it->ButtonId, state.*mapping.Field);
						break;
					}
				}
			}
		}

	public:
		//Returns true while at least one port has buttons pressed
		bool Set(uint32_t port, DebugControllerState state)
		{
			std::lock_guard<std::mutex> guard(_lock);
			_state[port] = state;
			for(DebugControllerState& s : _state) {
				if(s.HasPressedButton()) {
					return true;
				}
			}
			return false;
		}

		bool SetInput(BaseControlDevice* device) override
		{
			shared_ptr<IConsole> console = _emu->GetConsole();
			if(!console) {
				return false;
			}
			BaseControlManager* controlManager = console->GetControlManager();
			IControllerHub* hub = dynamic_cast<IControllerHub*>(device);

			std::lock_guard<std::mutex> guard(_lock);
			bool hubChanged = false;
			for(uint8_t port = 0; port < 8; port++) {
				if(!_state[port].HasPressedButton()) {
					continue;
				}

				//Same numbering as the debugger's input overrides (controllers behind a multitap count individually)
				shared_ptr<BaseControlDevice> target = controlManager->GetControlDeviceByIndex(port);
				if(!target) {
					continue;
				}

				if(target.get() == device) {
					Apply(device, _state[port]);
				} else if(hub) {
					for(int i = 0; i < hub->GetHubPortCount(); i++) {
						if(hub->GetController(i) == target) {
							Apply(target.get(), _state[port]);
							hubChanged = true;
						}
					}
				}
			}

			if(hubChanged) {
				hub->RefreshHubState();
			}
			//Let other providers (netplay, etc.) run too
			return false;
		}
	};

	McpInputProvider _mcpInput;

	//Save states kept in memory by name (an agent can try something and go back without touching the disk)
	constexpr size_t MaxStateSlots = 64;
	std::mutex _slotLock;
	std::map<string, string> _stateSlots;

	//Address spaces of the CPUs (same sizes as MemoryDumper::GetMemorySize); these need the debugger to be read
	uint32_t GetCpuMemorySize(MemoryType type)
	{
		switch(type) {
			case MemoryType::SnesMemory: return 0x1000000;
			case MemoryType::SpcMemory: return 0x10000;
			case MemoryType::NecDspMemory: return _emu->GetMemory(MemoryType::DspProgramRom).Size;
			case MemoryType::Sa1Memory: return 0x1000000;
			case MemoryType::GsuMemory: return 0x1000000;
			case MemoryType::Cx4Memory: return 0x1000000;
			case MemoryType::St018Memory: return 0x20000;
			case MemoryType::GameboyMemory: return 0x10000;
			case MemoryType::NesMemory: return 0x10000;
			case MemoryType::NesPpuMemory: return 0x4000;
			case MemoryType::PceMemory: return 0x10000;
			case MemoryType::SmsMemory: return 0x10000;
			case MemoryType::GbaMemory: return 0x10000000;
			case MemoryType::WsMemory: return 0x100000;
			default: return 0;
		}
	}

	//Memory types whose writes need more than a plain buffer write (see MemoryDumper::InternalSetMemoryValues)
	bool NeedsDebuggerToWrite(MemoryType type)
	{
		switch(type) {
			case MemoryType::SnesCgRam:
			case MemoryType::NesSpriteRam:
			case MemoryType::NesSecondarySpriteRam:
			case MemoryType::NesPaletteRam:
			case MemoryType::PcePaletteRam:
			case MemoryType::SmsPaletteRam:
			case MemoryType::SpcDspRegisters:
				return true;
			default:
				return DebugUtilities::IsRelativeMemory(type);
		}
	}
	//Maps every address of [start, start+length) of the main CPU's address space to the plain memory buffer behind it
	//(no debugger needed). Returns false if any address is a register, open bus, or belongs to a CPU other than the main one.
	bool MapCpuRange(MemoryType type, uint32_t start, uint32_t length, bool forWrite, vector<std::pair<uint8_t*, uint32_t>>& out)
	{
		shared_ptr<IConsole> console = _emu->GetConsole();
		if(!console || !DebugUtilities::IsRelativeMemory(type)) {
			return false;
		}
		vector<CpuType> cpus = console->GetCpuTypes();
		if(cpus.empty() || DebugUtilities::GetCpuMemoryType(cpus[0]) != type) {
			return false;
		}
		uint32_t size = GetCpuMemorySize(type);
		if(length == 0 || start >= size || length > size - start) {
			return false;
		}

		out.clear();
		out.reserve(length);
		for(uint32_t i = 0; i < length; i++) {
			AddressInfo rel = { (int32_t)(start + i), type };
			AddressInfo abs = console->GetAbsoluteAddress(rel);
			if(abs.Address < 0 || abs.Type == MemoryType::None || DebugUtilities::IsRelativeMemory(abs.Type)) {
				return false;
			}
			if(forWrite && (NeedsDebuggerToWrite(abs.Type) || DebugUtilities::IsRom(abs.Type))) {
				return false;
			}
			ConsoleMemoryInfo mem = _emu->GetMemory(abs.Type);
			if(!mem.Memory || (uint32_t)abs.Address >= mem.Size) {
				return false;
			}
			out.push_back({ (uint8_t*)mem.Memory + abs.Address, 0 });
		}
		return true;
	}
}

extern "C"
{
	//Holds buttons on a controller (0-7) until called again; a state with no pressed button releases it
	DllExport void __stdcall McpSetInput(uint32_t port, DebugControllerState state)
	{
		if(port >= 8) {
			return;
		}

		bool active = _mcpInput.Set(port, state);
		//Unregister first so the provider is never listed twice; (re)register to follow ROM changes (new control manager)
		_emu->UnregisterInputProvider(&_mcpInput);
		if(active) {
			_emu->RegisterInputProvider(&_mcpInput);
		}
	}

	//Size of a memory type for the loaded game; CPU address spaces are reported for the CPUs the game has
	DllExport uint32_t __stdcall McpGetMemorySize(MemoryType type)
	{
		if(DebugUtilities::IsRelativeMemory(type)) {
			shared_ptr<IConsole> console = _emu->GetConsole();
			if(!console) {
				return 0;
			}
			vector<CpuType> cpus = console->GetCpuTypes();
			if(std::find(cpus.begin(), cpus.end(), DebugUtilities::ToCpuType(type)) == cpus.end()) {
				return 0;
			}
			return GetCpuMemorySize(type);
		}
		return _emu->GetMemory(type).Size;
	}

	//Reads from a memory buffer of the console. Returns the number of bytes read, or -1 if the type needs the debugger.
	DllExport int32_t __stdcall McpReadMemory(MemoryType type, uint32_t start, uint32_t length, uint8_t* output)
	{
		if(DebugUtilities::IsRelativeMemory(type)) {
			return -1;
		}
		ConsoleMemoryInfo mem = _emu->GetMemory(type);
		if(!mem.Memory || start >= mem.Size) {
			return 0;
		}
		uint32_t count = std::min(length, mem.Size - start);
		memcpy(output, (uint8_t*)mem.Memory + start, count);
		return (int32_t)count;
	}

	//Writes to a memory buffer of the console. Returns the number of bytes written, or -1 if the type needs the debugger.
	DllExport int32_t __stdcall McpWriteMemory(MemoryType type, uint32_t start, uint8_t* data, uint32_t length)
	{
		if(NeedsDebuggerToWrite(type)) {
			return -1;
		}
		ConsoleMemoryInfo mem = _emu->GetMemory(type);
		if(!mem.Memory || start >= mem.Size) {
			return 0;
		}
		uint32_t count = std::min(length, mem.Size - start);
		memcpy((uint8_t*)mem.Memory + start, data, count);
		return (int32_t)count;
	}

	//Reads a CPU address space (NesMemory...) by mapping each address to the buffer behind it. Returns the number of bytes read,
	//or -1 if some address cannot be mapped to plain memory (registers, open bus): then the debugger is needed.
	DllExport int32_t __stdcall McpReadCpuMemory(MemoryType type, uint32_t start, uint32_t length, uint8_t* output)
	{
		vector<std::pair<uint8_t*, uint32_t>> ptrs;
		if(!MapCpuRange(type, start, length, false, ptrs)) {
			return -1;
		}
		for(uint32_t i = 0; i < length; i++) {
			output[i] = *ptrs[i].first;
		}
		return (int32_t)length;
	}

	//Writes a CPU address space the same way; only RAM is written (ROM, palettes and registers return -1: use the debugger).
	DllExport int32_t __stdcall McpWriteCpuMemory(MemoryType type, uint32_t start, uint8_t* data, uint32_t length)
	{
		vector<std::pair<uint8_t*, uint32_t>> ptrs;
		if(!MapCpuRange(type, start, length, true, ptrs)) {
			return -1;
		}
		for(uint32_t i = 0; i < length; i++) {
			*ptrs[i].first = data[i];
		}
		return (int32_t)length;
	}

	//FC-LINK cable state as sent to the MCP server; layouts must match UI/Mcp/McpNative.cs
	struct McpFcLinkConsole
	{
		int64_t Cycle;
		uint32_t ProgramCounter;
		uint8_t Out;
		uint8_t InputLines;
		uint8_t Master;
		uint8_t Reserved;
	};

	struct McpFcLinkStatus
	{
		int32_t Mode;
		int32_t ConsoleCount;
		int64_t StartOffset;
		McpFcLinkConsole Consoles[2];
	};

	struct McpFcLinkEdge
	{
		int64_t Cycle;
		int64_t Out;
	};

	//Console 1 or 2 of the running NES game, nullptr when there is none
	static NesConsole* GetNesConsole(uint32_t number)
	{
		shared_ptr<IConsole> console = _emu->GetConsole();
		NesConsole* nes = dynamic_cast<NesConsole*>(console.get());
		if(!nes || number < 1 || number > 2) {
			return nullptr;
		}
		return number == 1 ? nes : nes->GetVsSubConsole();
	}

	DllExport void __stdcall McpGetFcLinkStatus(McpFcLinkStatus* status)
	{
		*status = {};
		auto lock = _emu->AcquireLock();
		NesConsole* main = GetNesConsole(1);
		if(!main || main->GetFcLinkMode() == FcLinkMode::Disabled) {
			return;
		}

		status->Mode = (int32_t)main->GetFcLinkMode();
		status->ConsoleCount = main->GetFcLinkMode() == FcLinkMode::TwoConsoles ? 2 : 1;
		for(int i = 0; i < status->ConsoleCount; i++) {
			NesConsole* console = GetNesConsole(i + 1);
			FcLinkCable* cable = console->GetFcLinkCable();
			McpFcLinkConsole& out = status->Consoles[i];
			out.Cycle = cable->GetTime();
			out.ProgramCounter = console->GetCpu()->GetState().PC;
			out.Out = cable->GetOut();
			out.InputLines = cable->GetInputLines(out.Cycle);
			out.Master = cable->IsMaster() ? 1 : 0;
			status->StartOffset = std::max(status->StartOffset, cable->GetTimeOffset());
		}
	}

	//Last output changes of one end of the cable, oldest first. Returns the number of entries written.
	DllExport int32_t __stdcall McpGetFcLinkTrace(uint32_t consoleNumber, McpFcLinkEdge* edges, uint32_t maxCount)
	{
		auto lock = _emu->AcquireLock();
		NesConsole* console = GetNesConsole(consoleNumber);
		if(!console || !console->GetFcLinkCable()) {
			return 0;
		}
		vector<FcLinkCable::Edge> trace = console->GetFcLinkCable()->GetTrace(maxCount);
		for(size_t i = 0; i < trace.size(); i++) {
			edges[i] = { trace[i].Time, trace[i].Out };
		}
		return (int32_t)trace.size();
	}

	//Reads the second console's CPU address space without side effects. Returns -1 when there is no second console.
	DllExport int32_t __stdcall McpReadSecondConsole(uint32_t start, uint32_t length, uint8_t* output)
	{
		auto lock = _emu->AcquireLock();
		NesConsole* console = GetNesConsole(2);
		if(!console) {
			return -1;
		}
		for(uint32_t i = 0; i < length; i++) {
			output[i] = console->DebugRead((uint16_t)(start + i));
		}
		return (int32_t)length;
	}

	//FNV-1a 64 hash of the raw PPU frame buffer (what the console rendered, before the video filter): cheap enough to call after every frame.
	//Returns 0 when there is no game or no frame yet.
	DllExport uint64_t __stdcall McpGetFrameHash()
	{
		shared_ptr<IConsole> console = _emu->GetConsole();
		if(!console) {
			return 0;
		}
		PpuFrameInfo frame = console->GetPpuFrame();
		if(!frame.FrameBuffer || frame.FrameBufferSize == 0) {
			return 0;
		}
		uint64_t hash = 14695981039346656037ULL;
		for(uint32_t i = 0; i < frame.FrameBufferSize; i++) {
			hash = (hash ^ frame.FrameBuffer[i]) * 1099511628211ULL;
		}

		//Include the screen of the second NES console (FC-LINK, Vs. DualSystem): its last finished frame
		NesConsole* nes = dynamic_cast<NesConsole*>(console.get());
		if(nes && nes->GetVsSubConsole()) {
			BaseNesPpu* ppu = nes->GetVsSubConsole()->GetPpu();
			uint8_t* second = (uint8_t*)ppu->GetScreenBuffer(ppu->GetCurrentScanline() < 240);
			for(uint32_t i = 0; i < frame.FrameBufferSize; i++) {
				hash = (hash ^ second[i]) * 1099511628211ULL;
			}
		}
		return hash;
	}

	//Saves the current state into the named in-memory slot (replaces it). Returns false if no game runs or too many slots exist.
	DllExport bool __stdcall McpSaveStateSlot(const char* name)
	{
		if(!_emu->IsRunning()) {
			return false;
		}

		std::lock_guard<std::mutex> guard(_slotLock);
		if(_stateSlots.find(name) == _stateSlots.end() && _stateSlots.size() >= MaxStateSlots) {
			return false;
		}

		std::stringstream stream(std::ios::in | std::ios::out | std::ios::binary);
		{
			auto lock = _emu->AcquireLock();
			_emu->GetSaveStateManager()->SaveState(stream);
			_emu->ProcessEvent(EventType::StateSaved);
		}
		_stateSlots[name] = stream.str();
		return true;
	}

	//Loads the named slot. Returns false if it doesn't exist or the state can't be loaded.
	DllExport bool __stdcall McpLoadStateFile(const char* path)
	{
		return _emu->GetSaveStateManager()->LoadState(string(path));
	}

	DllExport bool __stdcall McpLoadStateSlot(const char* name)
	{
		string data;
		{
			std::lock_guard<std::mutex> guard(_slotLock);
			auto it = _stateSlots.find(name);
			if(it == _stateSlots.end()) {
				return false;
			}
			data = it->second;
		}

		std::stringstream stream(data, std::ios::in | std::ios::binary);
		auto lock = _emu->AcquireLock();
		bool result = _emu->GetSaveStateManager()->LoadState(stream);
		if(result) {
			_emu->ProcessEvent(EventType::StateLoaded);
		}
		return result;
	}

	//Deletes one slot, or all of them when name is empty. Returns how many were deleted.
	DllExport int32_t __stdcall McpDeleteStateSlot(const char* name)
	{
		std::lock_guard<std::mutex> guard(_slotLock);
		if(name[0] == 0) {
			int32_t count = (int32_t)_stateSlots.size();
			_stateSlots.clear();
			return count;
		}
		return (int32_t)_stateSlots.erase(name);
	}

	//Writes the slot names (and sizes in bytes) as "name\tsize\n" lines. Returns the length of the text, or -1 if the buffer is too small.
	DllExport int32_t __stdcall McpListStateSlots(char* buffer, int32_t maxSize)
	{
		std::lock_guard<std::mutex> guard(_slotLock);
		string text;
		for(auto& slot : _stateSlots) {
			text += slot.first + "\t" + std::to_string(slot.second.size()) + "\n";
		}
		if((int32_t)text.size() + 1 > maxSize) {
			return -1;
		}
		memcpy(buffer, text.c_str(), text.size() + 1);
		return (int32_t)text.size();
	}
}
