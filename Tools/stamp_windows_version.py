"""Write the Unity player version to the unsigned Windows launcher before packaging."""
import ctypes as C
from ctypes import wintypes as W
from pathlib import Path
import re
import struct
import sys


def version_numbers(version):
    if not re.fullmatch(r'(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2}', version):
        raise ValueError(f'Expected a three-part numeric version, received {version!r}')
    major, minor, patch = map(int, version.split('.'))
    if max(major, minor, patch) > 65535:
        raise ValueError('Version exceeds Windows 16-bit fields')
    return (major << 16) | minor, patch << 16


def patch_version_resource(raw, version, high, low):
    # Preserve every unrelated VERSIONINFO node verbatim. Only the two fixed
    # number pairs and their strings in each existing translation can change.
    def visit(node, parents):
        size, units, text = struct.unpack_from('<3H', node)
        if not 6 < size <= len(node):
            raise ValueError('Invalid VERSIONINFO node size')
        end = 6
        while end + 2 <= size and node[end:end + 2] != b'\0\0':
            end += 2
        if end + 2 > size:
            raise ValueError('Unterminated VERSIONINFO key')
        key = node[6:end].decode('utf-16le')
        value_start = (end + 5) & ~3
        value_end = value_start + units * (2 if text else 1)
        if units and value_end > size:
            raise ValueError(f'Invalid VERSIONINFO value for {key}')

        changed = False
        if not parents:
            if (key != 'VS_VERSION_INFO' or text or units < 52 or
                    struct.unpack_from('<I', node, value_start)[0] != 0xFEEF04BD):
                raise ValueError('Missing VS_FIXEDFILEINFO')
            result = bytearray(node[:value_end])
            changed = struct.unpack_from('<4I', result, value_start + 8) != (high, low, high, low)
            struct.pack_into('<4I', result, value_start + 8, high, low, high, low)
        elif len(parents) == 3 and parents[1] == 'StringFileInfo' and key in ('FileVersion', 'ProductVersion'):
            value = (version + '\0').encode('utf-16le')
            if node[value_start:value_end].decode('utf-16le').rstrip('\0') == version:
                return node
            result = bytearray(node[:value_start] + value)
            struct.pack_into('<HH', result, 0, len(result), len(value) // 2)
            return bytes(result)
        elif ((parents == ('VS_VERSION_INFO',) and key == 'StringFileInfo') or
              parents == ('VS_VERSION_INFO', 'StringFileInfo')):
            result = bytearray(node[:value_end])
        else:
            return node

        pos = (value_end + 3) & ~3
        while pos + 6 <= size:
            length, = struct.unpack_from('<H', node, pos)
            if length < 6 or pos + length > size:
                raise ValueError(f'Invalid child in {key}')
            result.extend(bytes(-len(result) % 4))
            child = node[pos:pos + length]
            patched = visit(child, parents + (key,))
            changed |= patched != child
            result.extend(patched)
            pos = (pos + length + 3) & ~3
        if not changed:
            return node
        struct.pack_into('<H', result, 0, len(result))
        return bytes(result)

    size, = struct.unpack_from('<H', raw)
    return visit(raw[:size], ()) + raw[size:]


def stamp(player, version):
    high, low = version_numbers(version)
    kernel = C.WinDLL('kernel32', use_last_error=True)
    callback = C.WINFUNCTYPE(W.BOOL, W.HMODULE, C.c_void_p, C.c_void_p, W.WORD, C.c_ssize_t)
    kernel.LoadLibraryExW.argtypes = [W.LPCWSTR, W.HANDLE, W.DWORD]
    kernel.LoadLibraryExW.restype = W.HMODULE
    kernel.EnumResourceLanguagesW.argtypes = [W.HMODULE, C.c_void_p, C.c_void_p, callback, C.c_ssize_t]
    kernel.FindResourceExW.argtypes = [W.HMODULE, C.c_void_p, C.c_void_p, W.WORD]
    kernel.FindResourceExW.restype = W.HANDLE
    kernel.SizeofResource.argtypes = [W.HMODULE, W.HANDLE]
    kernel.SizeofResource.restype = W.DWORD
    kernel.LoadResource.argtypes = [W.HMODULE, W.HANDLE]
    kernel.LoadResource.restype = W.HANDLE
    kernel.LockResource.argtypes = [W.HANDLE]
    kernel.LockResource.restype = C.c_void_p
    kernel.FreeLibrary.argtypes = [W.HMODULE]
    kernel.BeginUpdateResourceW.argtypes = [W.LPCWSTR, W.BOOL]
    kernel.BeginUpdateResourceW.restype = W.HANDLE
    kernel.UpdateResourceW.argtypes = [W.HANDLE, C.c_void_p, C.c_void_p, W.WORD, C.c_void_p, W.DWORD]
    kernel.EndUpdateResourceW.argtypes = [W.HANDLE, W.BOOL]

    module = kernel.LoadLibraryExW(str(player), None, 2)  # LOAD_LIBRARY_AS_DATAFILE
    if not module:
        raise C.WinError(C.get_last_error())
    languages = []

    @callback
    def collect_language(_module, _type, _name, language, _param):
        languages.append(language)
        return True

    changes = {}
    try:
        if not kernel.EnumResourceLanguagesW(module, 16, 1, collect_language, 0):
            raise C.WinError(C.get_last_error())
        for language in languages:
            resource = kernel.FindResourceExW(module, 16, 1, language)
            if not resource:
                raise C.WinError(C.get_last_error())
            length = kernel.SizeofResource(module, resource)
            address = kernel.LockResource(kernel.LoadResource(module, resource))
            if not length or not address:
                raise C.WinError(C.get_last_error())
            raw = C.string_at(address, length)
            patched = patch_version_resource(raw, version, high, low)
            if patched != raw:
                changes[language] = patched
    finally:
        kernel.FreeLibrary(module)
    if not changes:
        return

    update = kernel.BeginUpdateResourceW(str(player), False)
    if not update:
        raise C.WinError(C.get_last_error())
    try:
        for language, data in changes.items():
            if not kernel.UpdateResourceW(update, 16, 1, language, data, len(data)):
                raise C.WinError(C.get_last_error())
    except BaseException:
        kernel.EndUpdateResourceW(update, True)
        raise
    if not kernel.EndUpdateResourceW(update, False):
        raise C.WinError(C.get_last_error())


if __name__ == '__main__':
    stamp(Path(sys.argv[1]), sys.argv[2])
