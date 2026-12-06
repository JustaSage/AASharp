"""Exercise host link creation and migration in a private local repository."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

SCRIPTS=Path(__file__).resolve().parents[1]/"maa-arknights-assistant/scripts"
sys.path.insert(0,str(SCRIPTS))
import maa_install_link as link
from maa_skill_update import ManagedInstall, REMOTE, SKILL


class InstallLinkTests(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory(prefix="maa host spaces ")
        self.addCleanup(temp.cleanup)
        self.folder=Path(temp.name).resolve()
        self.manager=ManagedInstall(root=self.folder/"managed", busy=lambda:False)
        self.source=self.manager.skill
        self.target=self.folder/"host & tools/skills"/SKILL
        self.source.mkdir(parents=True)
        self.target.parent.mkdir(parents=True)
        self.git("init","--quiet","--initial-branch=main")
        self.git("remote","add","origin",REMOTE)
        (self.manager.repo/".gitignore").write_text("**/__pycache__/\n**/bin/\n**/obj/\n*.dll\n")
        (self.source/"SKILL.md").write_bytes(b"# skill v1\n")
        (self.source/"scripts").mkdir()
        (self.source/"scripts/example.py").write_bytes(b"print('example')\n")
        self.commit("first")
        mock=patch.object(link,"ManagedInstall",return_value=self.manager)
        mock.start()
        self.addCleanup(mock.stop)

    def git(self,*args):
        env={**os.environ,"GIT_CONFIG_GLOBAL":os.devnull,"GIT_CONFIG_NOSYSTEM":"1",
             "GIT_AUTHOR_NAME":"Fixture","GIT_COMMITTER_NAME":"Fixture",
             "GIT_AUTHOR_EMAIL":"fixture@example.test","GIT_COMMITTER_EMAIL":"fixture@example.test"}
        return subprocess.check_output(["git","-c","core.hooksPath="+os.devnull,*args],
                                       cwd=self.manager.repo,env=env,stderr=subprocess.STDOUT)

    def commit(self,msg):
        self.git("add","-A")
        self.git("commit","-qm",msg)
        self.git("update-ref","refs/remotes/origin/main","HEAD")

    def connect(self):
        return link.link_skill(self.source,self.target)

    def backups(self):
        base=self.target.parent.parent/".maa-skill-backups"
        return list(base.iterdir()) if base.exists() else []

    def old_copy(self):
        shutil.copytree(self.source,self.target)

    def test_new_link_and_idempotent_reuse(self):
        self.assertEqual(self.connect(),self.target)
        self.assertEqual(self.connect(),self.target)
        self.assertEqual(self.target.resolve(),self.source)
        self.assertFalse(self.backups())

    def test_older_clean_copy_migrates_and_preserves_cache_outside_host_directory(self):
        self.old_copy()
        (self.target/"SKILL.md").write_bytes(b"# skill v1\r\n")
        cache=self.target/"scripts/__pycache__/example.cpython-314.pyc"
        cache.parent.mkdir()
        cache.write_bytes(b"old cache")
        (self.source/"SKILL.md").write_bytes(b"# skill v2\n")
        self.commit("second")
        self.connect()
        self.assertEqual(self.target.resolve(),self.source)
        self.assertEqual((self.target/"SKILL.md").read_bytes(),b"# skill v2\n")
        backup,=self.backups()
        self.assertFalse(backup.is_relative_to(self.target.parent))
        self.assertEqual((backup/"SKILL.md").read_bytes(),b"# skill v1\r\n")
        self.assertEqual((backup/cache.relative_to(self.target)).read_bytes(),b"old cache")

    def test_refuses_modified_files_unknown_content_and_embedded_app(self):
        self.old_copy()
        for rel in ("SKILL.md","scripts/new.py","bridge/windows/obj/notes.txt",
                    "scripts/__pycache__/unknown.cpython-314.pyc","keep.app/Contents/Info.plist"):
            with self.subTest(rel=rel):
                f=self.target/rel
                f.parent.mkdir(parents=True,exist_ok=True)
                f.write_bytes(b"edited")
                with self.assertRaises(ValueError):
                    self.connect()
                self.assertEqual(f.read_bytes(),b"edited")
                self.assertFalse(self.backups())
                checked=self.target.resolve()
                self.assertEqual(checked,self.target)
                shutil.rmtree(checked)
                self.old_copy()

    def test_refuses_foreign_link_invalid_source_and_target(self):
        other=self.folder/"other"
        other.mkdir()
        link._create(other,self.target)
        with self.assertRaisesRegex(ValueError,"其他位置"):
            self.connect()
        self.assertEqual(self.target.resolve(),other)
        for source,target in ((other,self.target),(self.source,Path("relative")/SKILL),
                              (self.source,self.folder/"different-name"),(self.source,self.source)):
            with self.subTest(target=target),self.assertRaises(ValueError):
                link.link_skill(source,target)

    def test_missing_or_unverified_native_build_preserves_old_directory(self):
        self.old_copy()
        original=self.target/link.DLL
        original.parent.mkdir(parents=True)
        original.write_bytes(b"MZ old build")
        with self.assertRaisesRegex(ValueError,"Release"):
            self.connect()
        managed=self.source/link.DLL
        built=self.source/link.BUILT_DLL
        built.parent.mkdir(parents=True)
        managed.write_bytes(b"MZ incorrect")
        built.write_bytes(b"MZ managed build")
        with self.assertRaisesRegex(ValueError,"Release"):
            self.connect()
        self.assertFalse(self.backups())
        managed.write_bytes(built.read_bytes())
        self.connect()
        self.assertEqual(original.read_bytes(),managed.read_bytes())
        backup,=self.backups()
        self.assertEqual((backup/link.DLL).read_bytes(),b"MZ old build")

    def test_link_failure_rolls_back_original(self):
        self.old_copy()
        make=link._create
        def create(src,dst):
            if dst==self.target:
                raise PermissionError("simulated host policy")
            make(src,dst)
        with patch.object(link,"_create",side_effect=create),self.assertRaises(PermissionError):
            self.connect()
        self.assertEqual(self.target.resolve(),self.target)
        self.assertEqual((self.target/"SKILL.md").read_bytes(),b"# skill v1\n")
        self.assertFalse(self.backups())

    def test_refuses_uncommitted_managed_source_or_busy_migration(self):
        self.old_copy()
        self.manager.busy=lambda:True
        with self.assertRaisesRegex(ValueError,"工作流"):
            self.connect()
        self.manager.busy=lambda:False
        (self.source/"scripts/example.py").write_bytes(b"local edit")
        with self.assertRaisesRegex(ValueError,"本地修改"):
            self.connect()
        self.assertEqual(self.target.resolve(),self.target)


if __name__=="__main__":
    unittest.main()
