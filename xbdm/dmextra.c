/*
 Copyright (c) 2013 Nathan LeRoux
 
 Permission is hereby granted, free of charge, to any person obtaining a copy
 of this software and associated documentation files (the "Software"), to deal
 in the Software without restriction, including without limitation the rights
 to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 copies of the Software, and to permit persons to whom the Software is
 furnished to do so, subject to the following conditions:
 
 The above copyright notice and this permission notice shall be included in
 all copies or substantial portions of the Software.
 
 THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
 AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
 THE SOFTWARE.
 */

#define NOD3D // Its inline functions would add their tables
#include "dmincludes.h"

// The exports that the 2012 build doesn't have, the commands of plugins, and the
// restart that leaves Wi-Fi first.
// This section comes after all other code, so that the rest of XBDM keeps the
// addresses of the 2012 build. With perfinfo and the boot guard it no longer fits in one
// page, so the tables and variables are 0x1000 later, and dmexports.c has grown too.
#pragma code_seg(".dmextra")
#pragma data_seg(".zdata")
#pragma comment(linker, "/merge:.zdata=.data")

// These are for the library. Naming them here gives them the order, and with it
// the addresses, that they have in the 2012 build.
#pragma comment(linker, "/include:RtlUnicodeToMultiByteN")
#pragma comment(linker, "/include:MmAllocatePhysicalMemoryEx")
#pragma comment(linker, "/include:MmFreePhysicalMemory")
#pragma comment(linker, "/include:MmQueryAddressProtect")
#pragma comment(linker, "/include:NtWaitForSingleObjectEx")
#pragma comment(linker, "/include:NtOpenFile")
#pragma comment(linker, "/include:KeDelayExecutionThread")
#pragma comment(linker, "/include:DebugBreak") // not called any more in a release build

// A command that a plugin registered through ordinal 30 or 72. These stay in
// the list for good, because the server thread walks it without a lock.
typedef struct _DMPLUGIN
{
	struct _DMPLUGIN *pNext;
	PDM_CMDPROC pdmcp; // NULL if the plugin removed the command
	char szName[64];
} DMPLUGIN, *PDMPLUGIN;

DMHRAPI HrPerfInfo(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc);

DMHRAPI HrPerfThreads(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc);
DMHRAPI HrDashboard(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc);
DMHRAPI HrTitleInfo(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc);
DMHRAPI HrFrames(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc);

// Built in, but listed here: rgbcmd can't grow without moving addresses. Being static,
// they need no code at boot.
static DMPLUGIN dmpFrames = { NULL, HrFrames, "frames" };
static DMPLUGIN dmpTitleInfo = { &dmpFrames, HrTitleInfo, "titleinfo" };
static DMPLUGIN dmpDashboard = { &dmpTitleInfo, HrDashboard, "dashboard" };
static DMPLUGIN dmpPerfThreads = { &dmpDashboard, HrPerfThreads, "perfthreads" };
static DMPLUGIN dmpPerfInfo = { &dmpPerfThreads, HrPerfInfo, "perfinfo" };

PDMPLUGIN pdmpFirst = &dmpPerfInfo;

static PDMPLUGIN FindPlugin(LPCSTR szName)
{
	PDMPLUGIN pdmp;

	for(pdmp = pdmpFirst;pdmp && stricmp(pdmp->szName, szName);pdmp = pdmp->pNext);

	return pdmp;
}

DMHRAPI DmRegisterCommandProcessorEx(LPCSTR szProcessor, PDM_CMDPROC pfn, BOOL fThread)
{
	PDMPLUGIN pdmp;

	if(!szProcessor || !szProcessor[0] || strlen(szProcessor) >= sizeof(pdmp->szName))
		return E_INVALIDARG;

	pdmp = FindPlugin(szProcessor);

	if(pdmp)
		pdmp->pdmcp = pfn;
	else if(pfn)
	{
		pdmp = (PDMPLUGIN)DmAllocatePool(sizeof(DMPLUGIN));
		if(!pdmp)
			return E_OUTOFMEMORY;

		strcpy(pdmp->szName, szProcessor);
		pdmp->pdmcp = pfn;
		pdmp->pNext = pdmpFirst;
		__lwsync();
		pdmpFirst = pdmp;
	}

	return XBDM_NOERR;
}

DMHRAPI DmRegisterCommandProcessor(LPCSTR szProcessor, PDM_CMDPROC pfn)
{
	return DmRegisterCommandProcessorEx(szProcessor, pfn, FALSE);
}

// The name of the command at *pi for the help command, NULL after the last one
__declspec(noinline) LPCSTR SzNextCommand(DWORD *pi)
{
	PDMPLUGIN pdmp;
	DWORD i;

	while(*pi < DM_BUILTIN_COMMANDS)
	{
		i = (*pi)++;

		if(rgbcmd[i].szName[0] != ' ') // Not one of the removed commands
			return rgbcmd[i].szName;
	}

	i = (*pi)++ - DM_BUILTIN_COMMANDS;

	for(pdmp = pdmpFirst;pdmp;pdmp = pdmp->pNext)
		if(pdmp->pdmcp && i-- == 0)
			return pdmp->szName;

	return NULL;
}

// Runs a command that isn't built in. sz holds its name, cch is the line's length.
__declspec(noinline) VOID DoPluginCommand(PDMCONN pdmc, DWORD cch, LPSTR sz, LPSTR szResp, DWORD cchResp,
	LPSTR szUnknown)
{
	PDMPLUGIN pdmp = FindPlugin(sz);
	PDM_CMDPROC pdmcp = pdmp ? pdmp->pdmcp : NULL;
	HRESULT hr;

	memcpy(sz, pdmc->szRecv, cch);
	sz[cch] = 0;
	if(cch && sz[cch - 1] == '\r')
		sz[cch - 1] = 0;

	if(!pdmcp)
	{
		DbgPrint(szUnknown, sz);
		SendHrSzResp(pdmc->s, XBDM_INVALIDCMD, SzStdResponse(XBDM_INVALIDCMD), sz);
		return;
	}

	szResp[0] = 0;

	pdmc->dmcc.HandlingFunction = NULL;
	pdmc->dmcc.DataSize = -1;
	pdmc->dmcc.Buffer = NULL;
	pdmc->dmcc.BufferSize = 0;
	pdmc->dmcc.CustomData = &pdmc->dmcd;
	pdmc->dmcc.BytesRemaining = 0;

	pdmc->hr = hr = pdmcp(sz, szResp, cchResp, &pdmc->dmcc);

	if(hr == XBDM_MULTIRESPONSE
		|| hr == XBDM_BINRESPONSE
		|| hr == XBDM_READYFORBIN)
		pdmc->bConversation = TRUE;

	if(!pdmc->bKeepAlive && SendHrSzResp(pdmc->s, hr, szResp[0] ? szResp : SzStdResponse(hr), sz) <= 0)
		pdmc->bShutdown = TRUE;
}

DMHRAPI DmGetProcAddress(HMODULE moduleHandle, DWORD ordinal, PVOID pAddress)
{
	NTSTATUS status;
	if(!moduleHandle || !ordinal || !pAddress)
		return E_INVALIDARG;
	status = XexGetProcedureAddress(moduleHandle, ordinal, pAddress);
	return NT_SUCCESS(status) ? XBDM_NOERR : XBDM_NOSUCHFILE;
}

XBDMAPI BOOL DmIsDebuggerPresent(void)
{
	return g_dmGlobals.bDebugging;
}

DMHRAPI DmSendNotificationString(LPCSTR sz)
{
	if(!sz) return E_INVALIDARG;
	DbgPrint("%s", sz);
	return XBDM_NOERR;
}

DMHRAPI DmReboot(DWORD dwFlags)
{
	return DmRebootEx(dwFlags, NULL, NULL, NULL);
}

DMHRAPI DmSetDumpMode(DWORD dwDumpMode)
{
	if(dwDumpMode > DM_DUMPMODE_DISABLED)
		return E_INVALIDARG;

	g_dmGlobals.dwDumpMode = dwDumpMode;
	g_dmGlobals.bDirty = TRUE;
	
	return XBDM_NOERR;
}

DMHRAPI DmGetDumpMode(DWORD * pdwDumpMode)
{
	if(!pdwDumpMode)
		return E_INVALIDARG;

	*pdwDumpMode = g_dmGlobals.dwDumpMode;

	return XBDM_NOERR;
}

VOID __stdcall DmFreePool(PVOID p)
{
	ExFreePool(p);
}

// Reads (fSet FALSE) or writes cb bytes at dwAddr, checking each page once
static __declspec(noinline) HRESULT HrCopyMemory(DWORD dwAddr, DWORD cb, PBYTE pb, BOOL fSet)
{
	DWORD dwEnd = dwAddr + cb;
	DWORD page = dwAddr + 0x1000;
	BOOL pageValid = TRUE;

	if(!pb)
		return E_INVALIDARG;

	while(pageValid && (dwAddr < dwEnd))
	{
		if((dwAddr ^ page) & 0xFFFFF000)
		{
			page = dwAddr & 0xFFFFF000;
			pageValid = MmIsAddressValid((LPVOID)dwAddr);
		}

		if(pageValid)
			pageValid = fSet ? FSetMemory(dwAddr, *pb) : FGetMemory(dwAddr, pb);

		pb++;
		dwAddr++;
	}

	if(!pageValid)
		return XBDM_MEMUNMAPPED;

	return XBDM_NOERR;
}

DMHRAPI DmGetMemory(LPCVOID lpbAddr, DWORD cb, LPVOID lpbBuf,
    LPDWORD pcbRet)
{
	return HrCopyMemory((DWORD)lpbAddr, cb, (PBYTE)lpbBuf, FALSE);
}

DMHRAPI DmSetMemory(LPVOID lpbAddr, DWORD cb, LPCVOID lpbBuf,
    LPDWORD pcbRet)
{
	return HrCopyMemory((DWORD)lpbAddr, cb, (PBYTE)lpbBuf, TRUE);
}

// The Wi-Fi driver of dashboard 17559 (nomni.xex, always at the same address)
#define NOMNI_DISCONNECT_SLOT	0x910CFAA8 // its routine that leaves the network, in the device's table
#define NOMNI_DISCONNECT		0x91097500
#define NOMNI_STATE				0x910D1088 // the upper half is 4 while connected
#define NOMNI_WORK				0x910D08F0 // 0x400 until its worker thread takes the request

// Restarts or turns off the console. On Wi-Fi, it first tells the access point that the
// console is leaving. Many routers otherwise still count the old connection and refuse the
// console for 15 to 50 seconds after it comes back.
__declspec(noinline) VOID DmpReturnToFirmware(DWORD dwHow)
{
	PDWORD pdw = (PDWORD)NOMNI_DISCONNECT_SLOT;
	int i;

	if(MmIsAddressValid(pdw) && *pdw == NOMNI_DISCONNECT && (*(PDWORD)NOMNI_STATE >> 16) == 4)
	{
		((VOID (*)(VOID))NOMNI_DISCONNECT)();
		for(i = 0;i < 50 && (*(volatile DWORD*)NOMNI_WORK & 0x400);i++)
			Sleep(10);
		Sleep(500); // time to send the frame
	}

	HalReturnToFirmware(dwHow);
}

DMHRAPI DmWalkLoadedModules(PDM_WALK_MODULES *ppdwm, PDMN_MODLOAD pdml)
{
	HRESULT hr;
	DMN_MODLOAD_EX dml;

	dml.SizeOfStruct = sizeof(DMN_MODLOAD_EX);

	hr = DmWalkLoadedModulesEx(ppdwm, &dml);

	if(pdml)
		memcpy(pdml, dml.Name, sizeof(DMN_MODLOAD));

	return hr;
}

DMHRAPI DmCloseLoadedModules(PDM_WALK_MODULES pdwm)
{
	return CloseWalkList(pdwm);
}

DMHRAPI DmCloseModuleSections(PDM_WALK_MODSECT pWalkMod)
{
	return CloseWalkList(pWalkMod);
}

DMHRAPI DmIsThreadStopped(DWORD dwThreadId, PDM_THREADSTOP pdmts)
{
	DM_THREADSTOP dmts;
	HRESULT hr;

	ZeroMemory(&dmts, sizeof(dmts));
	hr = HrThreadStopped(dwThreadId, &dmts);
	*pdmts = dmts;

	return hr;
}

DMHRAPI DmStopOn(DWORD dwStopFlags, BOOL fStop)
{
	// We should probably be synchronizing this for when titles feel like being dicks and not synchronizing
	// Oh well :/

	if(fStop)
		g_dmGlobals.dwStopFlags |= dwStopFlags;
	else
		g_dmGlobals.dwStopFlags &= ~dwStopFlags;

	return XBDM_NOERR;
}

DMHRAPI DmSuspendThread(DWORD dwThreadId)
{
	return HrSetSuspended(dwThreadId, TRUE);
}

DMHRAPI DmResumeThread(DWORD dwThreadId)
{
	return HrSetSuspended(dwThreadId, FALSE);
}

// Boot guard, as in XSharper. Hdd:\xbdm.boot counts the boots that ended within a minute. After two
// in a row XBDM stays off for one boot, so a bug in it can't make a boot loop. Errors go to
// Hdd:\xbdm.log. shortcut: no guard and no log without a hard disk, add USB if someone needs it
#define GUARD_OK_MS		60000
#define GUARD_MAX_FAILS	2

extern EX_TITLE_TERMINATE_REGISTRATION titleRegistration;
extern EX_THREAD_REGISTRATION threadRegistration;

// Arrays, so that they go to .zdata and not among the strings of the 2012 build
static char szGuardPath[] = "Hdd:\\xbdm.boot";
static char szLogPath[] = "Hdd:\\xbdm.log";
static char szLogGuard[] = "boot guard: the last %d boots ended within %d s, XBDM is off for this boot\r\n";
static char szLogStart[] = "start: kernel, xam or DashLaunch not found (dashlaunch 0x%x, data 0x%x), XBDM is off\r\n";
static char szLogNet[] = "network: error %d on port 730 (%d: 0 = TCP, 1 = UDP), XBDM may not answer\r\n";
#pragma section(".zdata", read, write)
static __declspec(allocate(".zdata")) char szLog[0x400] = { 0 };
static __declspec(allocate(".zdata")) DWORD dwGuardStart = 0; // 0 if there is nothing to delete

static VOID WriteWholeFile(LPCSTR szPath, LPCSTR sz)
{
	NTSTATUS (*pfnFlush)(HANDLE FileHandle, PIO_STATUS_BLOCK IoStatusBlock) = NULL;
	IO_STATUS_BLOCK iosb;
	HMODULE hKernel;
	HANDLE h;

	if(FAILED(FCreateFile(&h, GENERIC_WRITE | SYNCHRONIZE, szPath, NULL, 0, 0, FILE_OVERWRITE_IF, FILE_SYNCHRONOUS_IO_NONALERT)))
		return;

	NtWriteFile(h, NULL, NULL, NULL, &iosb, (PVOID)sz, strlen(sz), NULL);

	// It has to be on the disk before anything can crash
	if(NT_SUCCESS(XexGetModuleHandle("xboxkrnl.exe", &hKernel)) && NT_SUCCESS(XexGetProcedureAddress(hKernel, 219, &pfnFlush)) && pfnFlush)
		pfnFlush(h, &iosb);
	NtClose(h);
}

// The file holds all errors since this boot
static VOID DmpLog(LPCSTR szFormat, DWORD dw1, DWORD dw2)
{
	DWORD cch = strlen(szLog);

	if(cch + 0x80 > sizeof(szLog))
		return;
	RtlSnprintf(szLog + cch, sizeof(szLog) - cch - 1, szFormat, dw1, dw2);
	WriteWholeFile(szLogPath, szLog);
}

static VOID GuardClear()
{
	FILE_DISPOSITION_INFORMATION fdi;
	IO_STATUS_BLOCK iosb;
	HANDLE h;

	dwGuardStart = 0;
	if(FAILED(FCreateFile(&h, DELETE | SYNCHRONIZE, szGuardPath, NULL, 0, 0, FILE_OPEN, FILE_SYNCHRONOUS_IO_NONALERT)))
		return;
	fdi.DeleteFile = TRUE;
	NtSetInformationFile(h, &iosb, &fdi, sizeof(fdi), FileDispositionInformation);
	NtClose(h);
}

// Starts XBDM, or returns FALSE and leaves nothing behind that could run after it is unloaded
__declspec(noinline) BOOL DmpBoot()
{
	char sz[2] = { '0', 0 };
	int cFails = 0;
	HANDLE h;

	if(NT_SUCCESS(FCreateFile(&h, GENERIC_READ | SYNCHRONIZE, szGuardPath, NULL, 0, FILE_SHARE_READ, FILE_OPEN, FILE_SYNCHRONOUS_IO_NONALERT)))
	{
		if(NT_SUCCESS(FReadFile(h, sz, 1)) && sz[0] >= '0' && sz[0] <= '9')
			cFails = sz[0] - '0';
		NtClose(h);
	}

	if(cFails >= GUARD_MAX_FAILS)
	{
		GuardClear(); // the next boot tries again
		DmpLog(szLogGuard, cFails, GUARD_OK_MS / 1000);
		return FALSE;
	}

	sz[0] = (char)('1' + cFails);
	WriteWholeFile(szGuardPath, sz);
	dwGuardStart = KeTimeStampBundle[4] | 1;

	if(DmDllMain())
		return TRUE;

	ExRegisterThreadNotification(&threadRegistration, FALSE);
	ExRegisterTitleTerminateNotification(&titleRegistration, FALSE);
	GuardClear();
	DmpLog(szLogStart, (DWORD)g_dmGlobals.hDashlaunch, (DWORD)g_dmGlobals.pLaunchData);
	return FALSE;
}

// Called by the server thread instead of stopping the console
__declspec(noinline) VOID DmpNetFailed()
{
	DmpLog(szLogNet, WSAGetLastError(), sockName != 0);
	if(dwGuardStart)
		GuardClear(); // the thread may end here, and this was not a crash
}

// The server thread's rest between two rounds. While it sends or receives a list or a file, and
// for a moment after, it only yields: during a game this thread may wake up just once per frame,
// and every round moves one line or one piece of a file.
// In GTA IV a rest of 1 ms and 20 ms of yielding still kept hardware thread 2 about 50% busy.
#define SERVER_BUSY_MS	5
static DWORD dwServerBusy = 1;

__declspec(noinline) VOID DmpServerPause(DWORD dwIdle)
{
	DWORD dwNow = KeTimeStampBundle[4]; // milliseconds
	int i;

	if(dwGuardStart && (int)(dwNow - dwGuardStart) >= GUARD_OK_MS)
		GuardClear(); // this boot stayed up

	for(i = 0;i < CONNECTION_MAX;i++)
		if(rgdmc[i].bActive && rgdmc[i].bConversation)
			dwServerBusy = dwNow;

	Sleep(dwNow - dwServerBusy < SERVER_BUSY_MS ? 0 : dwIdle);
}

// perfinfo: load of the hardware threads and the GPU, memory and temperatures.
// The measuring method is from NovaPerf (bobber360). Nothing runs until the first request,
// and the timer stops itself when the requests stop.
#define PERF_HW_THREADS		6
#define PERF_SAMPLE_MS		7 // no common multiple with a 16.7 ms frame
#define PERF_IDLE_SAMPLES	(5000 / PERF_SAMPLE_MS) // stop after 5 seconds without a request
#define PERF_SLOTS			128 // threads that ran between two requests, a power of 2
#define PERF_MIN_SAMPLES	20 // below this a new percentage would be noise
#define PERF_RBBM_STATUS	0x7FC81740
#define PERF_GPU_DRAWING	0x5F601020 // the units that draw, not the wait for vsync

typedef VOID (*PFNPERFDPC)(PVOID Dpc, PVOID Context, PVOID Arg1, PVOID Arg2);

typedef struct _PERF_MM_STATISTICS
{
	DWORD Size;
	DWORD TotalPages;
	DWORD KernelPages;
	DWORD Title[11]; // the first one is the available pages
	DWORD System[11]; // the same
	DWORD HighestPage;
} PERF_MM_STATISTICS; // 68

typedef struct _PERF_HIT
{
	DWORD Thread; // the KTHREAD while counting, the thread id in the answer
	DWORD cHits;
} PERF_HIT;

typedef struct _PERF_TABLE
{
	DWORD cSamples;
	PERF_HIT rgHit[PERF_SLOTS];
} PERF_TABLE;

typedef struct _DMPERF
{
	ULONGLONG Timer[8]; // KTIMER, 28
	ULONGLONG Dpc[4]; // KDPC, 1C

	VOID (*KeInitializeDpc)(PVOID Dpc, PFNPERFDPC Routine, PVOID Context);
	VOID (*KeInitializeTimerEx)(PVOID Timer, DWORD Type, DWORD ProcessType);
	BOOL (*KeSetTimerEx)(PVOID Timer, LONGLONG DueTime, LONG Period, PVOID Dpc);
	BOOL (*KeCancelTimer)(PVOID Timer);
	NTSTATUS (*MmQueryStatistics)(PERF_MM_STATISTICS *Statistics);
	VOID (*HalSendSMCMessage)(PVOID Message, PVOID Reply);

	BOOL bPrepared, bReady;
	volatile BOOL bRunning;
	volatile DWORD cIdle; // samples since the last request

	// perfthreads: the timer fills one table while the other one is read
	PERF_TABLE *pTables;
	volatile DWORD iTable;
	volatile DWORD cDetail; // samples left to count by thread

	PBYTE volatile Prcb[PERF_HW_THREADS];
	volatile DWORD cAll, cGpu, cHw[PERF_HW_THREADS];
	DWORD cAllLast, cGpuLast, cHwLast[PERF_HW_THREADS]; // at the last request
	int nGpu, nHw[PERF_HW_THREADS]; // percent, -1 if there is no value
	DWORD cSamples;
} DMPERF;

// Next to the other data of this file, because .bss would move the variables of the 2012 build
static __declspec(allocate(".zdata")) DMPERF perf = { { 0 } };

// An array, so that it goes to .zdata and not among the strings of the 2012 build
static char szPerfThreadFormat[] = "%x %d\r\n";
static char szPerfFormat[] = "hw0=%d hw1=%d hw2=%d hw3=%d hw4=%d hw5=%d gpu=%d samples=%d totalkb=%d freekb=%d cputemp=%d gputemp=%d edramtemp=%d boardtemp=%d width=%d height=%d";

static VOID PerfCount(PERF_TABLE *pTable, DWORD dwThread)
{
	DWORD i, c;

	// A thread object is AB0 long, so the low bits say nothing
	for(i = dwThread >> 7, c = 0;c < PERF_SLOTS;i++, c++)
	{
		PERF_HIT *pHit = &pTable->rgHit[i % PERF_SLOTS];

		if(!pHit->Thread)
			pHit->Thread = dwThread;
		if(pHit->Thread == dwThread)
		{
			pHit->cHits++;
			return;
		}
	}
}

// Runs in the timer's DPC: only reads that were checked before
static VOID PerfSample(PVOID Dpc, PVOID Context, PVOID Arg1, PVOID Arg2)
{
	PERF_TABLE *pTable = NULL;
	DWORD i, dwThread;

	if(++perf.cIdle > PERF_IDLE_SAMPLES)
	{
		perf.KeCancelTimer(perf.Timer);
		perf.bRunning = FALSE;
		return;
	}

	if(perf.cDetail)
	{
		perf.cDetail--;
		pTable = &perf.pTables[perf.iTable];
		pTable->cSamples++;
	}

	// +0 is the current thread, +8 the idle thread
	for(i = 0;i < PERF_HW_THREADS;i++)
	{
		if(!perf.Prcb[i])
			continue;

		dwThread = *(volatile DWORD*)perf.Prcb[i];
		if(dwThread == *(volatile DWORD*)(perf.Prcb[i] + 8))
			continue;

		perf.cHw[i]++;
		if(pTable)
			PerfCount(pTable, dwThread); // only the address: the thread may end at any time
	}

	if(*(volatile DWORD*)PERF_RBBM_STATUS & PERF_GPU_DRAWING)
		perf.cGpu++;

	perf.cAll++;
}

// Runs once on each hardware thread, to tell where its control block is
static DWORD __stdcall PerfFindPrcb(LPVOID lpParam)
{
	DWORD i = (DWORD)lpParam;
	PBYTE pb = (PBYTE)KeGetCurrentPcr()->Prcb;

	// With another kernel layout, this hardware thread is left out
	if(pb && pb[0x0C] == i && *(PDWORD)pb && *(PDWORD)(pb + 8))
		perf.Prcb[i] = pb;

	ExTerminateThread(0);
	return 0;
}

static BOOL PerfResolve(DWORD dwOrdinal, PVOID ppfn)
{
	return NT_SUCCESS(XexGetProcedureAddress(g_dmGlobals.hKernel, dwOrdinal, ppfn)) && *(PDWORD)ppfn;
}

static VOID PerfPrepare()
{
	HANDLE h;
	DWORD i;

	perf.bPrepared = TRUE;
	perf.nGpu = -1;
	for(i = 0;i < PERF_HW_THREADS;i++)
		perf.nHw[i] = -1;

	// Looked up here, because imports would move the import table
	if(!PerfResolve(198, &perf.MmQueryStatistics))
		perf.MmQueryStatistics = NULL;
	if(!PerfResolve(41, &perf.HalSendSMCMessage))
		perf.HalSendSMCMessage = NULL;

	if(!PerfResolve(111, &perf.KeInitializeDpc) || !PerfResolve(117, &perf.KeInitializeTimerEx)
		|| !PerfResolve(167, &perf.KeSetTimerEx) || !PerfResolve(84, &perf.KeCancelTimer))
		return;

	// The top byte is the hardware thread. The rest is what the server thread uses.
	for(i = 0;i < PERF_HW_THREADS;i++)
		if(NT_SUCCESS(ExCreateThread(&h, 0x4000, NULL, NULL, PerfFindPrcb, (LPVOID)i, (0x01000000 << i) | 0x4A6)))
			NtClose(h);

	perf.KeInitializeDpc(perf.Dpc, PerfSample, NULL);
	perf.KeInitializeTimerEx(perf.Timer, 0, 0); // process type 0: not tied to the title
	perf.bReady = TRUE;
}

// Starts the timer if it isn't running. Returns TRUE if it was, so there is something to read.
static BOOL PerfRun()
{
	if(!perf.bPrepared)
		PerfPrepare();
	if(!perf.bReady)
		return FALSE;

	perf.cIdle = 0;
	if(perf.bRunning)
		return TRUE;

	perf.bRunning = TRUE;
	perf.KeSetTimerEx(perf.Timer, -10000LL * PERF_SAMPLE_MS, PERF_SAMPLE_MS, perf.Dpc);
	return FALSE;
}

// Percentages since the last request
static VOID PerfUpdate()
{
	DWORD i, c, n = perf.cAll - perf.cAllLast;

	if(n < PERF_MIN_SAMPLES)
		return;

	for(i = 0;i < PERF_HW_THREADS;i++)
	{
		c = perf.cHw[i];
		perf.nHw[i] = perf.Prcb[i] ? min((c - perf.cHwLast[i]) * 100 / n, 100) : -1;
		perf.cHwLast[i] = c;
	}

	c = perf.cGpu;
	perf.nGpu = min((c - perf.cGpuLast) * 100 / n, 100);
	perf.cGpuLast = c;

	perf.cAllLast += n;
	perf.cSamples = n;
}

DMHRAPI HrPerfInfo(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc)
{
	PERF_MM_STATISTICS mms;
	DISPLAY_INFORMATION display;
	BYTE rgbMsg[16], rgbReply[16];
	int nTotal = -1, nFree = -1, nWidth, nHeight, i;
	int *pnRect;
	int rgnTemp[4] = { -1, -1, -1, -1 }; // CPU, GPU, eDRAM, board in tenths of a degree

	if(!pdmcc)
		return E_FAIL;

	if(PerfRun())
		PerfUpdate();

	if(perf.MmQueryStatistics)
	{
		ZeroMemory(&mms, sizeof(mms));
		mms.Size = sizeof(mms);
		if(NT_SUCCESS(perf.MmQueryStatistics(&mms)))
		{
			nTotal = mms.TotalPages * 4;
			nFree = (mms.Title[0] + mms.System[0]) * 4;
		}
	}

	if(perf.HalSendSMCMessage)
	{
		ZeroMemory(rgbMsg, sizeof(rgbMsg));
		ZeroMemory(rgbReply, sizeof(rgbReply));
		rgbMsg[0] = 7; // read the temperatures
		perf.HalSendSMCMessage(rgbMsg, rgbReply);
		if(rgbReply[0] == 7)
			for(i = 0;i < 4;i++)
				rgnTemp[i] = (rgbReply[1 + i * 2] | (rgbReply[2 + i * 2] << 8)) * 10 / 256;
	}

	// The size of the title's own picture, before it is scaled to the TV
	ZeroMemory(&display, sizeof(display));
	VdGetCurrentDisplayInformation(&display);
	nWidth = display.FrontBufferWidth;
	nHeight = display.FrontBufferHeight;

	// The front buffer is rounded up to 32 pixels. The part that is really shown is the source
	// rectangle of the scaler: x1, y1, x2, y2 at 08.
	pnRect = (int*)((PBYTE)&display + 0x08);
	if(pnRect[2] - pnRect[0] > nWidth - 32 && pnRect[2] - pnRect[0] < nWidth)
		nWidth = pnRect[2] - pnRect[0];
	if(pnRect[3] - pnRect[1] > nHeight - 32 && pnRect[3] - pnRect[1] < nHeight)
		nHeight = pnRect[3] - pnRect[1];

	RtlSnprintf(szResponse, cchResponse, szPerfFormat,
		perf.nHw[0], perf.nHw[1], perf.nHw[2], perf.nHw[3], perf.nHw[4], perf.nHw[5], perf.nGpu, perf.cSamples,
		nTotal, nFree, rgnTemp[0], rgnTemp[1], rgnTemp[2], rgnTemp[3],
		nWidth, nHeight);

	return XBDM_NOERR;
}

DMHRAPI HrReportPerfThreads(PDM_CMDCONT pdmcc, LPSTR szResponse, DWORD cchResponse)
{
	PERF_HIT *pHit = (PERF_HIT*)pdmcd->rgb;

	if(pdmcd->ib == pdmcd->cch)
	{
		DmFreePool(pdmcd->rgb);
		return XBDM_ENDOFLIST;
	}

	pdmcc->DataSize = 0;
	for(;pdmcd->ib < pdmcd->cch && pdmcc->DataSize + 0x18 < pdmcc->BufferSize;pdmcd->ib++)
		pdmcc->DataSize += RtlSprintf((char*)pdmcc->Buffer + pdmcc->DataSize, szPerfThreadFormat,
			pHit[pdmcd->ib].Thread, pHit[pdmcd->ib].cHits);

	return XBDM_NOERR;
}

// Which threads ran since the last request: "id samples" lines. The first one has id 0 and the
// number of all samples. The counting stops 5 seconds after the last request.
DMHRAPI HrPerfThreads(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc)
{
	PERF_TABLE *pTable;
	PERF_HIT *pHit;
	PLIST_ENTRY ple;
	DWORD i, j;
	BYTE irql;

	if(!pdmcc)
		return E_FAIL;

	PerfRun();
	if(!perf.bReady)
		return E_FAIL;

	if(!perf.pTables)
	{
		// Kept for good, the timer may still use it
		pTable = (PERF_TABLE*)DmAllocatePool(2 * sizeof(PERF_TABLE));
		if(!pTable)
			return E_OUTOFMEMORY;
		ZeroMemory(pTable, 2 * sizeof(PERF_TABLE));
		perf.pTables = pTable;
		__lwsync();
	}

	pHit = (PERF_HIT*)DmAllocatePool((PERF_SLOTS + 1) * sizeof(PERF_HIT));
	if(!pHit)
		return E_OUTOFMEMORY;

	pTable = &perf.pTables[perf.iTable];
	ZeroMemory(&perf.pTables[!perf.iTable], sizeof(PERF_TABLE));
	__lwsync();
	perf.iTable = !perf.iTable;
	perf.cDetail = PERF_IDLE_SAMPLES;

	pHit[0].Thread = 0;
	pHit[0].cHits = pTable->cSamples;
	pdmcd->cch = 1;

	// The threads that still exist, as in DmGetThreadList, but with XBDM's own
	irql = KfAcquireSpinLock(&g_dmDebug.KeSystemProcess->ThreadListLock);
	KeAcquireSpinLockAtRaisedIrql(&g_dmDebug.KeTitleProcess->ThreadListLock);

	ple = g_dmDebug.KeSystemProcess->ThreadListHead.Flink;
	for(i = 0;i < 2;i++)
	{
		for(;ple != &g_dmDebug.KeSystemProcess->ThreadListHead && ple != &g_dmDebug.KeTitleProcess->ThreadListHead;ple = ple->Flink)
		{
			PKTHREAD pthr = CONTAINING_RECORD(ple, KTHREAD, ThreadListEntry);

			for(j = 0;j < PERF_SLOTS;j++)
				if(pTable->rgHit[j].Thread == (DWORD)pthr && pdmcd->cch <= PERF_SLOTS)
				{
					pHit[pdmcd->cch].Thread = (DWORD)pthr->ThreadId;
					pHit[pdmcd->cch++].cHits = pTable->rgHit[j].cHits;
					break;
				}
		}
		ple = g_dmDebug.KeTitleProcess->ThreadListHead.Flink;
	}

	KeReleaseSpinLockFromRaisedIrql(&g_dmDebug.KeTitleProcess->ThreadListLock);
	KfReleaseSpinLock(&g_dmDebug.KeSystemProcess->ThreadListLock, irql);

	pdmcd->rgb = (LPSTR)pHit;
	pdmcd->ib = 0;
	pdmcc->HandlingFunction = HrReportPerfThreads;

	return XBDM_MULTIRESPONSE;
}

// Leaves the title for the dashboard, like Xbox Home in the Guide. DashLaunch turns that into
// the Default of launch.ini. magicboot can't: it passes an empty name, only NULL means the dashboard.
DMHRAPI HrDashboard(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc)
{
	VOID (*pfnLaunchTitle)(LPCSTR szName, DWORD dwFlags) = NULL;

	if(!pdmcc || FAILED(XexGetProcedureAddress(g_dmGlobals.hXam, 420, &pfnLaunchTitle)) || !pfnLaunchTitle)
		return E_FAIL;

	// A stopped title could not leave
	DwChangeExecState(DMN_EXEC_START, TRUE, FALSE, FALSE);
	pfnLaunchTitle(NULL, 0);

	return XBDM_NOERR;
}

static char szTitleSection[] = "%08X";
static char szTitleFormat[] = "titleid=0x%08x data=0x%08x size=0x%08x";

// Where the running title keeps its own data: name, achievements, pictures (XDBF). Homebrew has none.
// Only the address: the PC reads it with getmem, which copes with a title that ends meanwhile.
DMHRAPI HrTitleInfo(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc)
{
	DWORD (*pfnGetTitleId)() = NULL;
	NTSTATUS (*pfnGetSection)(HANDLE hModule, LPCSTR szName, PVOID *ppData, PDWORD pcbData) = NULL;
	HANDLE *phTitle = NULL;
	PVOID pData = NULL;
	DWORD dwTitleId, cb = 0;
	char sz[16];

	if(!pdmcc || !PerfResolve(406, &pfnGetSection) || !PerfResolve(403, &phTitle)
		|| FAILED(XexGetProcedureAddress(g_dmGlobals.hXam, 463, &pfnGetTitleId)) || !pfnGetTitleId)
		return E_FAIL;

	dwTitleId = pfnGetTitleId();
	RtlSnprintf(sz, sizeof(sz), szTitleSection, dwTitleId);
	if(!*phTitle || !NT_SUCCESS(pfnGetSection(*phTitle, sz, &pData, &cb)))
		pData = NULL, cb = 0;

	RtlSnprintf(szResponse, cchResponse, szTitleFormat, dwTitleId, pData, cb);
	return XBDM_NOERR;
}

// frames: how long each frame was on the screen, in ms. Looks every millisecond whether the GPU
// shows another front buffer, so nothing in the game is hooked. shortcut: a game that draws every
// frame into the same buffer gives none, count its swaps if one turns up.
#define FRAME_BUFFER_REG	0x7FC86110
#define FRAME_SLOTS			256 // a power of 2
#define FRAME_IDLE_MS		5000 // stop after this long without a request

typedef struct _DMFRAMES
{
	ULONGLONG Timer[8];
	ULONGLONG Dpc[4];
	BOOL bPrepared;
	volatile BOOL bRunning;
	volatile DWORD dwAsked; // time of the last request
	DWORD dwBuffer, dwShown; // the buffer on the screen, and since when. 0 if not known yet
	volatile DWORD iWrite, iRead;
	WORD rgMs[FRAME_SLOTS];
} DMFRAMES;

static __declspec(allocate(".zdata")) DMFRAMES frames = { { 0 } };
static char szFramesFormat[] = "%x ";

// Runs in the timer's DPC
static VOID FrameSample(PVOID Dpc, PVOID Context, PVOID Arg1, PVOID Arg2)
{
	DWORD dwNow = KeTimeStampBundle[4], dwBuffer = *(volatile DWORD*)FRAME_BUFFER_REG;

	if((int)(dwNow - frames.dwAsked) > FRAME_IDLE_MS)
	{
		perf.KeCancelTimer(frames.Timer);
		frames.bRunning = FALSE;
		return;
	}

	if(dwBuffer == frames.dwBuffer)
		return;

	if(frames.dwShown && frames.iWrite - frames.iRead < FRAME_SLOTS)
	{
		frames.rgMs[frames.iWrite % FRAME_SLOTS] = (WORD)min(dwNow - frames.dwShown, 0xFFFF);
		__lwsync();
		frames.iWrite++;
	}
	frames.dwBuffer = dwBuffer;
	frames.dwShown = dwNow | !dwNow;
}

// The frames since the last request, as hex numbers. What doesn't fit comes with the next one.
DMHRAPI HrFrames(LPCSTR szCommand, LPSTR szResponse, DWORD cchResponse, PDM_CMDCONT pdmcc)
{
	DWORD cch = 0, iEnd;

	if(!pdmcc)
		return E_FAIL;

	if(!perf.bPrepared)
		PerfPrepare();
	if(!perf.bReady)
		return E_FAIL;

	if(!frames.bPrepared)
	{
		perf.KeInitializeDpc(frames.Dpc, FrameSample, NULL);
		perf.KeInitializeTimerEx(frames.Timer, 0, 0);
		frames.bPrepared = TRUE;
	}

	szResponse[0] = 0;
	frames.dwAsked = KeTimeStampBundle[4];
	if(!frames.bRunning)
	{
		frames.dwBuffer = *(volatile DWORD*)FRAME_BUFFER_REG; // its frame started before, so it isn't counted
		frames.dwShown = 0;
		frames.iRead = frames.iWrite;
		frames.bRunning = TRUE;
		perf.KeSetTimerEx(frames.Timer, -10000LL, 1, frames.Dpc);
		return XBDM_NOERR;
	}

	iEnd = frames.iWrite;
	__lwsync();
	for(;frames.iRead != iEnd && cch + 16 < cchResponse;frames.iRead++)
		cch += RtlSprintf(szResponse + cch, szFramesFormat, frames.rgMs[frames.iRead % FRAME_SLOTS]);

	return XBDM_NOERR;
}
