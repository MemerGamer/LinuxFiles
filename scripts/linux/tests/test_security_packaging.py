import hashlib
import os
from pathlib import Path
import shlex
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]


class SecurityPackagingTests(unittest.TestCase):
    def test_templates_fail_closed(self):
        for name in ('creel', 'creel-bin'):
            recipe = ROOT / 'packaging/linux/aur' / name / 'PKGBUILD'
            result = subprocess.run(['bash', '-c', 'source "$1"', 'test', str(recipe)], capture_output=True)
            self.assertNotEqual(0, result.returncode)

    def test_generates_pinned_source_and_binary(self):
        with tempfile.TemporaryDirectory() as directory:
            directory = Path(directory)
            for name in ('creel-linux-x64.tar.gz', 'creel-packaging.tar.gz', 'creel-1.2.3.tar.gz'):
                (directory / name).write_bytes(name.encode())
            for kind in ('source', 'binary'):
                out = directory / kind
                subprocess.run(['bash', str(ROOT / 'scripts/linux/gen-aur.sh'), '1.2.3', str(directory), str(out), kind], check=True, capture_output=True, env={**os.environ, 'AUR_SRCINFO_FALLBACK': '1'})
                recipe = (out / 'PKGBUILD').read_text()
                self.assertNotIn("'SKIP'", recipe)
                names = ['creel-1.2.3.tar.gz'] if kind == 'source' else ['creel-linux-x64.tar.gz', 'creel-packaging.tar.gz']
                for name in names:
                    checksum = hashlib.sha256((directory / name).read_bytes()).hexdigest()
                    self.assertIn(checksum, recipe)
                    self.assertIn(checksum, (out / '.SRCINFO').read_text())
                subprocess.run(['bash', '-c', 'source "$1"', 'test', str(out / 'PKGBUILD')], check=True)

    def test_checked_in_srcinfo_matches_the_recipes(self):
        with tempfile.TemporaryDirectory() as directory:
            directory = Path(directory)
            for name in ('creel-linux-x64.tar.gz', 'creel-packaging.tar.gz', 'creel-0.1.0.tar.gz'):
                (directory / name).touch()
            for name, version, kind in (('creel', '0.1.0', 'source'), ('creel-bin', '0.1.0-alpha18', 'binary')):
                out = directory / name
                subprocess.run(['bash', str(ROOT / 'scripts/linux/gen-aur.sh'), version, str(directory), str(out), kind], check=True, capture_output=True, env={**os.environ, 'AUR_SRCINFO_FALLBACK': '1'})
                generated = (out / '.SRCINFO').read_text().replace(hashlib.sha256().hexdigest(), 'UNGENERATED')
                self.assertEqual(generated, (ROOT / 'packaging/linux/aur' / name / '.SRCINFO').read_text())

    def test_renamed_packages_replace_the_old_one(self):
        recipe = ROOT / 'packaging/linux/aur'
        moved = (recipe / 'linuxfiles-bin/.SRCINFO').read_text()
        new = (recipe / 'creel-bin/.SRCINFO').read_text()
        self.assertIn('\tdepends = creel-bin>=0.1.0alpha18\n', moved)
        self.assertIn('\tpkgver = 0.1.0alpha18\n', moved)
        self.assertNotIn('provides', moved)
        self.assertNotIn('conflicts', moved)
        self.assertIn('\tconflicts = linuxfiles-bin<0.1.0alpha18\n', new)
        self.assertIn('\treplaces = linuxfiles-bin\n', new)

    def test_install_replaces_linuxfiles_and_keeps_user_data(self):
        with tempfile.TemporaryDirectory() as directory:
            directory = Path(directory)
            source = directory / 'publish'
            source.mkdir()
            (source / 'Files.dll').touch()
            prefix = directory / 'prefix'
            old = 'io.github.memergamer.LinuxFiles'
            for name in ('share/linuxfiles/Files.dll', 'bin/files', f'share/applications/{old}.desktop', f'share/metainfo/{old}.metainfo.xml', 'share/creel/database.db'):
                (prefix / name).parent.mkdir(parents=True, exist_ok=True)
                (prefix / name).write_text('old')
            environment = {**os.environ, 'XDG_DATA_HOME': str(prefix / 'share')}
            subprocess.run(['bash', str(ROOT / 'scripts/linux/install-local.sh'), '--from', str(source), '--prefix', str(prefix)], check=True, capture_output=True, env=environment)

            self.assertTrue((prefix / 'lib/creel/Files.dll').exists())
            self.assertFalse((prefix / 'share/linuxfiles').exists())
            self.assertFalse((prefix / f'share/metainfo/{old}.metainfo.xml').exists())
            self.assertEqual('creel', os.readlink(prefix / 'bin/files'))
            alias = (prefix / f'share/applications/{old}.desktop').read_text()
            self.assertIn('X-Creel-Alias=true', alias)
            self.assertIn(f'Exec="{prefix}/bin/creel" %U', alias)
            self.assertEqual('old', (prefix / 'share/creel/database.db').read_text())

            # The launcher finds the app through both names.
            app = prefix / 'lib/creel/Files'
            app.write_text('#!/bin/sh\necho "started $*"\n')
            app.chmod(0o755)
            for command in ('creel', 'files'):
                result = subprocess.run([str(prefix / 'bin' / command), '--new-window'], check=True, capture_output=True, text=True)
                self.assertEqual('started --new-window\n', result.stdout)

            subprocess.run(['bash', str(ROOT / 'scripts/linux/uninstall-local.sh'), '--prefix', str(prefix)], check=True, capture_output=True)
            self.assertEqual({'share/creel/database.db'}, {str(path.relative_to(prefix)) for path in prefix.rglob('*') if not path.is_dir() and path.suffix != '.cache'})

    def test_install_exec_round_trip(self):
        with tempfile.TemporaryDirectory() as directory:
            directory = Path(directory)
            source = directory / 'publish'
            source.mkdir()
            (source / 'Files.dll').touch()
            tools = directory / 'tools'
            tools.mkdir()
            for name in ('update-desktop-database', 'gtk-update-icon-cache'):
                (tools / name).write_text('#!/bin/sh\nexit 0\n')
                (tools / name).chmod(0o755)
            for suffix in ('space prefix', 'amp&ersand', 'pipe|prefix', 'quote"prefix', 'percent%f', 'back\\slash', 'dollar$`prefix'):
                prefix = directory / suffix
                subprocess.run(['bash', str(ROOT / 'scripts/linux/install-local.sh'), '--from', str(source), '--prefix', os.path.relpath(prefix)], check=True, capture_output=True, env={**os.environ, 'PATH': str(tools) + ':' + os.environ['PATH']})
                desktop = (prefix / 'share/applications/io.github.memergamer.Creel.desktop').read_text()
                for line in desktop.splitlines():
                    if line.startswith('Exec='):
                        value = line[5:]
                        # Undo desktop-entry escaping, then Exec argument quoting and literal percent codes.
                        value = value.replace('\\\\', '\\').replace('\\t', '\t')
                        executable = shlex.split(value)[0].replace('\\$', '$').replace('\\`', '`').replace('%%', '%')
                        self.assertEqual(str(prefix / 'bin/creel'), executable)
