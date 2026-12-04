"""Process pool for independent Create Area work.

The worker interpreter is the same embedded runtime (sys.executable) started with
the spawn method. Workers run below normal priority so a game in the foreground
keeps its frame rate, and they belong to a kill-on-close job object owned by the
main worker: if it exits, crashes or is killed by a cancelled build, every pool
process exits with it. Workers return their printed progress lines, and the main
worker replays them in task order, so Create Area's "Show details" log stays the
same.

BOROUGH_PARALLEL=0 selects the serial path. A positive number caps the pool.
BOROUGH_PARALLEL_RESERVE sets how many logical processors stay free for the
game (default 6).
"""
import contextlib
import ctypes
import io
import multiprocessing
import os
import sys
import types
import uuid
from concurrent.futures import FIRST_COMPLETED, ProcessPoolExecutor, wait
from concurrent.futures.process import BrokenProcessPool

RESERVED_PROCESSORS = 6
# Measured peak private memory of one Whole City section worker, plus headroom.
WORKER_BYTES = int(2.5 * 2**30)
BELOW_NORMAL_PRIORITY_CLASS = 0x4000
JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000
JOB_OBJECT_ASSIGN_PROCESS = 0x0001
ERROR_FILE_NOT_FOUND = 2


class MEMORYSTATUSEX(ctypes.Structure):
    _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong),
                ("ullTotalPhys", ctypes.c_ulonglong), ("ullAvailPhys", ctypes.c_ulonglong),
                ("ullTotalPageFile", ctypes.c_ulonglong), ("ullAvailPageFile", ctypes.c_ulonglong),
                ("ullTotalVirtual", ctypes.c_ulonglong), ("ullAvailVirtual", ctypes.c_ulonglong),
                ("ullAvailExtendedVirtual", ctypes.c_ulonglong)]


def available_memory():
    """Bytes a new process can still commit and keep resident, or None when unknown."""
    if os.name != "nt":
        return None
    status = MEMORYSTATUSEX()
    status.dwLength = ctypes.sizeof(status)
    if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)):
        return None
    return min(status.ullAvailPhys, status.ullAvailPageFile)


def _setting(name, default):
    value = os.environ.get(name, "").strip()
    if not value:
        return default
    if not value.isdigit():
        raise ValueError(f"{name} must be a whole number.")
    return int(value)


def worker_count(tasks):
    """Pool size for this many independent tasks; 0 selects the serial path."""
    cap = _setting("BOROUGH_PARALLEL", None)
    if cap == 0 or tasks < 2:
        return 0
    count = (os.cpu_count() or 1) - _setting("BOROUGH_PARALLEL_RESERVE", RESERVED_PROCESSORS)
    memory = available_memory()
    if memory is not None:
        count = min(count, memory // WORKER_BYTES)
    if cap is not None:
        count = min(count, cap)
    count = min(count, tasks)
    return count if count >= 2 else 0


# ----- Worker side -----

def _initialize(job_name):
    if os.name != "nt":
        return
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.GetCurrentProcess.restype = ctypes.c_void_p
    kernel.OpenJobObjectW.restype = ctypes.c_void_p
    kernel.OpenJobObjectW.argtypes = (ctypes.c_ulong, ctypes.c_bool, ctypes.c_wchar_p)
    kernel.SetPriorityClass.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.AssignProcessToJobObject.argtypes = (ctypes.c_void_p, ctypes.c_void_p)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    me = kernel.GetCurrentProcess()
    if not kernel.SetPriorityClass(me, BELOW_NORMAL_PRIORITY_CLASS):
        raise OSError(ctypes.get_last_error(), "Could not lower the generation worker's priority.")
    job = kernel.OpenJobObjectW(JOB_OBJECT_ASSIGN_PROCESS, False, job_name)
    if not job:
        error = ctypes.get_last_error()
        if error == ERROR_FILE_NOT_FOUND:
            # The main worker already closed the job: every task finished before this
            # worker started, or the build stopped. Leave without running anything.
            os._exit(0)
        raise OSError(error, "Could not open the generation worker job object.")
    try:
        if not kernel.AssignProcessToJobObject(job, me):
            raise OSError(ctypes.get_last_error(), "Could not join the generation worker job object.")
    finally:
        # Only the main worker may hold the job open: when its handle closes, every worker ends.
        kernel.CloseHandle(job)


def _captured(function, argument):
    lines = io.StringIO()
    with contextlib.redirect_stdout(lines):
        result = function(argument)
    return result, lines.getvalue()


# ----- Main side -----

class _JOBOBJECT_BASIC_LIMIT_INFORMATION(ctypes.Structure):
    _fields_ = [("PerProcessUserTimeLimit", ctypes.c_longlong), ("PerJobUserTimeLimit", ctypes.c_longlong),
                ("LimitFlags", ctypes.c_ulong), ("MinimumWorkingSetSize", ctypes.c_size_t),
                ("MaximumWorkingSetSize", ctypes.c_size_t), ("ActiveProcessLimit", ctypes.c_ulong),
                ("Affinity", ctypes.c_size_t), ("PriorityClass", ctypes.c_ulong), ("SchedulingClass", ctypes.c_ulong)]


class _JOBOBJECT_EXTENDED_LIMIT_INFORMATION(ctypes.Structure):
    _fields_ = [("BasicLimitInformation", _JOBOBJECT_BASIC_LIMIT_INFORMATION),
                ("IoInfo", ctypes.c_ulonglong * 6), ("ProcessMemoryLimit", ctypes.c_size_t),
                ("JobMemoryLimit", ctypes.c_size_t), ("PeakProcessMemoryUsed", ctypes.c_size_t),
                ("PeakJobMemoryUsed", ctypes.c_size_t)]


def _kill_on_close_job(name):
    """A named job that terminates its processes when the main worker's handle closes."""
    if os.name != "nt":
        return None
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateJobObjectW.restype = ctypes.c_void_p
    kernel.CreateJobObjectW.argtypes = (ctypes.c_void_p, ctypes.c_wchar_p)
    kernel.SetInformationJobObject.argtypes = (ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_ulong)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    job = kernel.CreateJobObjectW(None, name)
    if not job:
        raise OSError("Could not create the generation worker job object.")
    info = _JOBOBJECT_EXTENDED_LIMIT_INFORMATION()
    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not kernel.SetInformationJobObject(job, 9, ctypes.byref(info), ctypes.sizeof(info)):
        kernel.CloseHandle(job)
        raise OSError("Could not configure the generation worker job object.")
    return job


@contextlib.contextmanager
def _without_main_script():
    """Stop spawned workers from re-running the main script (or a runpy'd bake) on import."""
    saved = sys.modules.get("__main__")
    sys.modules["__main__"] = types.ModuleType("__main__")
    try:
        yield
    finally:
        sys.modules["__main__"] = saved


def run_ordered(function, items, workers, label):
    """Run function(item) in a process pool and yield (item, result) as each finishes.

    Each task's printed progress lines are written to this process's stdout when
    that task completes. A worker crash raises RuntimeError naming the label."""
    items = list(items)
    name = "BoroughDriveArea-" + uuid.uuid4().hex
    job = _kill_on_close_job(name)
    context = multiprocessing.get_context("spawn")
    context.set_executable(sys.executable)
    pool = ProcessPoolExecutor(workers, mp_context=context, initializer=_initialize, initargs=(name,))
    try:
        with _without_main_script():
            pending = {pool.submit(_captured, function, item): item for item in items}
        while pending:
            finished, _ = wait(pending, return_when=FIRST_COMPLETED)
            for future in sorted(finished, key=lambda f: items.index(pending[f])):
                item = pending.pop(future)
                try:
                    result, lines = future.result()
                except BrokenProcessPool as error:
                    raise RuntimeError(f"A generation worker stopped unexpectedly while {label}. "
                                       "Retry the build; set BOROUGH_PARALLEL=0 to build serially.") from error
                sys.stdout.write(lines)
                sys.stdout.flush()
                yield item, result
    finally:
        pool.shutdown(wait=False, cancel_futures=True)
        if job is not None:
            # Closing the last handle terminates any worker still running.
            ctypes.windll.kernel32.CloseHandle(ctypes.c_void_p(job))
