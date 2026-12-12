"""Run the installed player's native UnzipFileWithName, Skin.Setup and Skin.LoadASM.

Usage: python tests/verify-player-parser.py GAME_DIRECTORY PACKAGE_DIRECTORY
Requires the 64-bit Windows Python and the player's original data files.
Inputs must be converter-generated packages with flat filenames. No GPU is needed.
"""
import argparse
import ctypes as ct
import json
import os
import tempfile
import zipfile
from pathlib import Path


class NativeSkinReader:
    def __init__(self, game, scratch):
        ptr, string = ct.c_void_p, ct.c_char_p
        data = game/'Malody V_Data'/'il2cpp_data'
        self.dll_dirs = [os.add_dll_directory(str(game)),
                         os.add_dll_directory(str(game/'Malody V_Data'/'Plugins'/'x86_64'))]
        self.library = ct.CDLL(str(game/'GameAssembly.dll'))

        def api(name, returns, *args):
            fn = getattr(self.library, 'il2cpp_'+name)
            fn.restype, fn.argtypes = returns, list(args)
            return fn

        api('set_data_dir', None, string)(os.fsencode(data))
        api('set_config_dir', None, string)(os.fsencode(data))
        api('set_temp_dir', None, string)(os.fsencode(scratch))
        self.argv = (string*1)(b'KeyBridgeSkinReader')
        api('set_commandline_arguments', None, ct.c_int, ct.POINTER(string), string)(
            1, self.argv, os.fsencode(game))
        if not api('init', ct.c_int, string)(b'KeyBridgeSkinReader'):
            raise RuntimeError('IL2CPP initialization failed')
        domain = api('domain_get', ptr)()
        open_assembly = api('domain_assembly_open', ptr, ptr, string)
        get_image = api('assembly_get_image', ptr, ptr)
        from_name = api('class_from_name', ptr, ptr, string, string)
        def find_class(assembly, namespace, name):
            asm = open_assembly(domain, assembly)
            found = from_name(get_image(asm), namespace, name) if asm else None
            if not found:
                raise RuntimeError('Missing '+namespace.decode()+'.'+name.decode()+' in '+assembly.decode())
            return found
        self.skin_class = find_class(b'Assembly-CSharp', b'Malody.Skin', b'Skin')
        self.zip_class = find_class(b'Helper', b'Malody.Utils', b'fbt')
        self.find_class = find_class
        self.create = api('object_new', ptr, ptr)
        self.class_of = api('object_get_class', ptr, ptr)
        self.method = api('class_get_method_from_name', ptr, ptr, string, ct.c_int)
        self.invoke = api('runtime_invoke', ptr, ptr, ptr, ct.POINTER(ptr), ct.POINTER(ptr))
        self.describe = api('format_exception', None, ptr, ptr, ct.c_int)
        self.box = api('object_unbox', ptr, ptr)
        self.string_new = api('string_new', ptr, string)
        self.chars = api('string_chars', ptr, ptr)
        self.length = api('string_length', ct.c_int, ptr)
        self.hold = api('gchandle_new', ct.c_uint32, ptr, ct.c_bool)
        self.release = api('gchandle_free', None, ct.c_uint32)
        self.handles = []
        self.shutdown = api('shutdown', None)

    def keep(self, obj):
        if obj:
            self.handles.append(self.hold(obj, False))
        return obj

    def method_call(self, klass, obj, name, args):
        method = self.method(klass, name.encode(), len(args))
        if not method:
            raise RuntimeError('Missing IL2CPP method '+name)
        return self.invoke_method(method, obj, name, args)

    def invoke_method(self, method, obj, name, args):
        exc = ct.c_void_p()
        params = (ct.c_void_p*len(args))(*args) if args else None
        result = self.invoke(method, obj, params, ct.byref(exc))
        if exc.value:
            msg = ct.create_string_buffer(2048)
            self.describe(exc.value, ct.addressof(msg), len(msg))
            raise RuntimeError(name+' '+msg.value.decode('utf-8', errors='replace'))
        return self.keep(result)

    def call(self, obj, name, *args):
        return self.method_call(self.class_of(obj), obj, name, args)

    def number(self, obj, getter):
        result = self.call(obj, getter)
        return ct.c_int32.from_address(self.box(result)).value

    def string(self, value):
        return ct.string_at(self.chars(value), self.length(value)*2).decode('utf-16-le')

    def read(self, pack, scratch):
        try:
            flag = ct.c_bool(True)
            source = self.keep(self.string_new(pack.resolve().as_posix().encode()))
            dest = self.keep(self.string_new((scratch.as_posix()+'/').encode()))
            extracted = self.method_call(self.zip_class, None, 'UnzipFileWithName',
                                         (source, dest, ct.addressof(flag)))
            if not extracted:
                raise ValueError('Player could not extract '+pack.name)
            output = Path(self.string(extracted)).resolve()
            if output.parent != scratch.resolve() or not (output/'info.asm').is_file():
                raise ValueError('Unexpected extraction directory '+str(output))
            skin = self.keep(self.create(self.skin_class))
            self.call(skin, '.ctor')
            success = self.call(skin, 'Setup', extracted, ct.addressof(flag))
            if not ct.c_bool.from_address(self.box(success)).value:
                raise ValueError('Skin.Setup rejected '+pack.name)
            layout = self.call(skin, 'LoadASM')
            if not layout:
                raise ValueError('Skin.LoadASM rejected '+pack.name)
            meta = self.call(layout, 'get_Meta')
            keys = self.call(meta, 'get_Key')
            return (self.string(self.call(meta, 'get_Title')), self.number(keys, 'get_Keys'),
                    self.number(meta, 'get_Mode'), self.number(self.call(layout, 'get_Modules'), 'get_Count'))
        finally:
            for handle in reversed(self.handles):
                self.release(handle)
            self.handles.clear()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('game', type=Path)
    parser.add_argument('packages', type=Path)
    args = parser.parse_args()
    files = sorted(args.packages.glob('*.msp')) if args.packages.is_dir() else [args.packages]
    if not files:
        parser.error('no .msp inputs')
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        reader = NativeSkinReader(args.game.resolve(), work)
        try:
            for pack in files:
                with zipfile.ZipFile(pack) as z:
                    if any(not name or name in ('.', '..') or any(c in name for c in '/\\:')
                           for name in z.namelist()):
                        raise ValueError('Expected a converter-generated flat MSP: '+pack.name)
                    skin_info = json.loads(z.read('info.json'))
                title, keys, mode, count = reader.read(pack, work)
                assert (title, keys, mode) == (skin_info['title'], skin_info['key'], skin_info['mode'])
                assert count > 0
                print(pack.name, keys, count, sep='\t', flush=True)
        finally:
            reader.shutdown()
    print('Native UnzipFileWithName, Setup and LoadASM passed', len(files), 'packages.')


if __name__ == '__main__':
    main()
