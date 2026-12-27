#pragma once
#include "pch.h"
#include "Shared/BaseControlDevice.h"
#include "NES/NesConsole.h"
#include "NES/NesCpu.h"
#include "Utilities/Serializer.h"

//FC-LINK: a cable between the expansion ports of two Famicoms (see docs/agents/fc-link.md)
//  OUT1 -> partner /D1, OUT2 -> partner /D2 ($4017 bits 1 and 2, inverted), /D3 grounded in the master's plug
//Every console has one cable end. The partner reads this end's outputs as they were at the reader's own time,
//so each end keeps a short journal of its output changes. In loopback mode the partner is the end itself.
class FcLinkCable : public BaseControlDevice
{
public:
	static constexpr uint8_t OutMask = 0x06;
	static constexpr uint8_t MasterBit = 0x08;
	static constexpr int JournalSize = 8;
	static constexpr int TraceSize = 1024;

	struct Edge
	{
		int64_t Time;
		uint8_t Out;
	};

private:
	NesConsole* _console = nullptr;
	FcLinkCable* _partner = nullptr;
	bool _master = false;
	int64_t _timeOffset = 0; //Power on delay of the second console, in CPU cycles

	//Newest edge is at _lastEdge; _baseOut is the level before the oldest edge still in the journal
	int64_t _edgeTime[JournalSize] = {};
	uint8_t _edgeOut[JournalSize] = {};
	uint8_t _lastEdge = 0;
	uint8_t _edgeCount = 0;
	uint8_t _baseOut = 0;
	uint8_t _out = 0;

	//History for diagnostics only (not part of the save state)
	Edge _trace[TraceSize] = {};
	uint32_t _traceCount = 0;

protected:
	void Serialize(Serializer& s) override
	{
		BaseControlDevice::Serialize(s);
		SV(_master);
		SV(_timeOffset);
		SVArray(_edgeTime, JournalSize);
		SVArray(_edgeOut, JournalSize);
		SV(_lastEdge);
		SV(_edgeCount);
		SV(_baseOut);
		SV(_out);

		if(!s.IsSaving()) {
			_traceCount = 0;
		}
	}

public:
	FcLinkCable(Emulator* emu, NesConsole* console) : BaseControlDevice(emu, ControllerType::None, BaseControlDevice::ExpDevicePort)
	{
		_console = console;
	}

	void Connect(FcLinkCable* partner, bool master, int64_t timeOffset)
	{
		_partner = partner;
		_master = master;
		_timeOffset = timeOffset;
	}

	void ResetLines()
	{
		_lastEdge = 0;
		_edgeCount = 0;
		_baseOut = 0;
		_out = 0;
		_traceCount = 0;
	}

	//Time on the clock both consoles share, in CPU cycles since the first console was powered on
	int64_t GetTime() { return (int64_t)_console->GetCpu()->GetCycleCount() + _timeOffset; }

	bool IsMaster() { return _master; }
	int64_t GetTimeOffset() { return _timeOffset; }
	uint8_t GetOut() { return _out; }
	FcLinkCable* GetPartner() { return _partner; }
	NesConsole* GetConsole() { return _console; }

	//OUT1/OUT2 as they were at the given time
	uint8_t GetOutAt(int64_t time)
	{
		for(int i = 0; i < _edgeCount; i++) {
			int index = (_lastEdge + JournalSize - i) % JournalSize;
			if(_edgeTime[index] <= time) {
				return _edgeOut[index];
			}
		}
		return _baseOut;
	}

	//Value of $4017 bits 1-3 as this console sees them at the given time
	uint8_t GetInputLines(int64_t time)
	{
		uint8_t partnerOut = _partner ? _partner->GetOutAt(time) : 0;
		return (~partnerOut & OutMask) | (_master ? MasterBit : 0);
	}

	//Returns the last "count" output changes, oldest first
	vector<Edge> GetTrace(uint32_t count)
	{
		uint32_t stored = _traceCount < TraceSize ? _traceCount : TraceSize;
		count = count < stored ? count : stored;

		vector<Edge> edges;
		for(uint32_t i = _traceCount - count; i < _traceCount; i++) {
			edges.push_back(_trace[i % TraceSize]);
		}
		return edges;
	}

	uint8_t ReadRam(uint16_t addr) override
	{
		if(addr != 0x4017 || !_partner) {
			return 0;
		}

		if(_console->IsVsMainConsole()) {
			//Let the second console catch up, so that its outputs are known up to this cycle
			_console->SyncFcLinkPartner(0);
		}
		return GetInputLines(GetTime());
	}

	void WriteRam(uint16_t addr, uint8_t value) override
	{
		uint8_t out = value & OutMask;
		if(addr != 0x4016 || out == _out) {
			return;
		}

		int64_t time = GetTime();
		uint8_t next = _edgeCount ? (_lastEdge + 1) % JournalSize : 0;
		if(_edgeCount == JournalSize) {
			_baseOut = _edgeOut[next]; //The oldest edge is about to be overwritten
		} else {
			_edgeCount++;
		}
		_edgeTime[next] = time;
		_edgeOut[next] = out;
		_lastEdge = next;
		_out = out;

		_trace[_traceCount % TraceSize] = { time, out };
		_traceCount++;
	}
};
