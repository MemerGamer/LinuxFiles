# Go-live checklist: LinuxFiles becomes Creel

The commands to publish the rename, in order. The rename pull request is [#344](https://github.com/MemerGamer/LinuxFiles/pull/344). Do the steps on one day: between step 2 and step 4 the links in the README point to a release that does not exist yet.

**Never create a new repository called `MemerGamer/LinuxFiles`.** GitHub sends the old address to the new one only as long as nothing else has that name. Installed LinuxFiles versions load their release notes from the old address, and the AUR recipe and the Nix flake of alpha17 download from it.

The release is more than the new name. The most important news for users is that it fixes several ways to lose or damage files (#347, #348 and #349), in alpha17 and earlier versions. That comes first in the notes, and the announcements below say it too.

## 0. Before

- [ ] #344 is green and reviewed.
- [ ] Nothing was merged to `main` after #350. Otherwise merge `main` into #344, wait for CI, and add what users notice to `CHANGELOG.md` and to `docs/linux-port/release-notes/0.1.0-alpha18.md`.
- [ ] Try the packages of the pull request by hand (artifacts of its "Nightly" and "Package Linux" runs): start with real LinuxFiles settings, check settings, tags, a saved FTP password, and that folders still open in the app. Then copy, move, extract with "Replace", delete and restore a few files you do not need.
- [ ] Set the release date. It is in one place only: `date="..."` of the first `<release>` in `packaging/linux/io.github.memergamer.Creel.metainfo.xml` (software centers show it). The changelog has no date for this release.

## 1. Announce it on #244

```sh
gh issue comment 244 -R MemerGamer/LinuxFiles --body "LinuxFiles is called Creel from today, with the app id io.github.memergamer.Creel. The repository moves to MemerGamer/Creel; old links keep working. The first release with the new name takes over your settings and fixes several ways to lose or damage files, so please update: https://github.com/MemerGamer/Creel/blob/main/docs/linux-port/rename-to-creel.md"
```

## 2. Rename the repository

```sh
gh repo rename Creel -R MemerGamer/LinuxFiles --yes
gh repo edit MemerGamer/Creel --description "Creel, a modern file manager for Linux. Unofficial port of Files, called LinuxFiles before."
```

Check that the old address answers with the new one, then update each local clone:

```sh
curl -sSL -o /dev/null -w '%{http_code} %{url_effective}\n' https://github.com/MemerGamer/LinuxFiles/releases/download/linux-v0.1.0-alpha17/SHA256SUMS
curl -sSL https://api.github.com/repos/MemerGamer/LinuxFiles/releases/tags/linux-v0.1.0-alpha17 | grep -m1 '"tag_name"'
git remote set-url origin https://MemerGamer@github.com/MemerGamer/Creel.git
```

The first command prints `200`, the second `linux-v0.1.0-alpha17`.

## 3. Merge the pull request

```sh
gh pr ready 344 -R MemerGamer/Creel
gh pr merge 344 -R MemerGamer/Creel --squash
```

The push to `main` replaces the nightly release with files called `Creel-nightly-*`.

## 4. Release 0.1.0-alpha18

```sh
git fetch origin && git switch --detach origin/main
gh release create linux-v0.1.0-alpha18 -R MemerGamer/Creel --draft --prerelease --target main \
  --title "Creel 0.1.0-alpha18" --notes-file docs/linux-port/release-notes/0.1.0-alpha18.md
gh release edit linux-v0.1.0-alpha18 -R MemerGamer/Creel --draft=false
gh run list -R MemerGamer/Creel -w "Package Linux" -b linux-v0.1.0-alpha18      # shows the run id; empty for a few seconds
gh run watch -R MemerGamer/Creel --exit-status <run id>
gh release view linux-v0.1.0-alpha18 -R MemerGamer/Creel --json assets -q '.assets[].name'
```

Go on when the release has `creel-linux-x64.tar.gz`, `creel-packaging.tar.gz`, `Creel-x86_64.AppImage`, `Creel-x86_64.flatpak`, `SHA256SUMS`, `PKGBUILD` and `SRCINFO`.

## 5. AUR

First the new package. The AUR creates it with the first push.

```sh
cd ~/Documents/aur
git clone ssh://aur@aur.archlinux.org/creel-bin.git && cd creel-bin
gh release download linux-v0.1.0-alpha18 -R MemerGamer/Creel -p PKGBUILD -p SRCINFO
mv SRCINFO .SRCINFO
makepkg --printsrcinfo | diff - .SRCINFO && makepkg -s \
  && git add PKGBUILD .SRCINFO && git commit -m "Creel 0.1.0-alpha18, replaces linuxfiles-bin" \
  && git push origin HEAD:master                              # builds, does not install, pushes only when that worked
```

Then the last `linuxfiles-bin`, which only pulls in `creel-bin`. Do not push it before `creel-bin` is online: an update of `linuxfiles-bin` would stop with "unable to satisfy dependency".

```sh
curl -s 'https://aur.archlinux.org/rpc/v5/info?arg[]=creel-bin' | grep -o '"Version":"[^"]*"'      # must print 0.1.0alpha18-1
cd ~/Documents/aur/linuxfiles-bin && git pull --ff-only aur master
for f in PKGBUILD .SRCINFO linuxfiles-bin.install; do
  gh api "repos/MemerGamer/Creel/contents/packaging/linux/aur/linuxfiles-bin/$f?ref=linux-v0.1.0-alpha18" -H "Accept: application/vnd.github.raw" > "$f"
done
makepkg --printsrcinfo | diff - .SRCINFO \
  && git add PKGBUILD .SRCINFO linuxfiles-bin.install && git commit -m "Moved to creel-bin" \
  && git push aur HEAD:master
```

Update one machine that has `linuxfiles-bin` with `yay -Syu` and agree to replace it.

## 6. Nix flake

```sh
cd <clone of the repository>
git switch -c nix/creel-alpha18 origin/main
gh release download linux-v0.1.0-alpha18 -R MemerGamer/Creel -p SHA256SUMS -D /tmp --clobber
scripts/linux/update-nix-flake.sh 0.1.0-alpha18 /tmp/SHA256SUMS
git commit -am "Code Quality: Pin the Nix flake to 0.1.0-alpha18"
git push -u origin nix/creel-alpha18
gh pr create -R MemerGamer/Creel --base main --title "Code Quality: Pin the Nix flake to 0.1.0-alpha18" --body "Moves the flake to the first Creel release."
```

## 7. Old links

- [ ] Edit the posts that announce LinuxFiles, with the new name and the file fixes: Reddit (r/linuxapps, r/unoplatform) and the pinned text of the GitHub Discussions, if any. Old GitHub links work without a change.
- [ ] Add a line on top of the alpha17 release: `gh release edit linux-v0.1.0-alpha17 -R MemerGamer/Creel --notes-file <file>`, with the text "LinuxFiles is called Creel now. Please update: alpha18 fixes several ways to lose or damage files. The newest release is on https://github.com/MemerGamer/Creel/releases" above the old notes (`gh release view linux-v0.1.0-alpha17 -R MemerGamer/Creel --json body -q .body`).
- [ ] Leave #161 open.
- [ ] After about a month, ask on the AUR page of `linuxfiles-bin` (*Submit Request*, type *Merge*) to merge it into `creel-bin`.

## If something goes wrong

Stop at the step that failed. Every step can be repeated, and nothing later depends on a half-finished one.

| Failed or regretted | What users see | Go on | Go back |
|---|---|---|---|
| 1, comment | Its link opens after step 3 | | Edit or delete the comment on #244 |
| 2, repository name | Old links work | Repeat the command | `gh repo rename LinuxFiles -R MemerGamer/Creel --yes`, then set the remote of each clone back |
| 3, merge | Only the nightly changes | `gh run rerun <run id> --failed` for a failed nightly | Revert the merge with a pull request, merge that, then go back in step 2 |
| 4, release without files | A release page without downloads; AUR and Nix still give alpha17 | `gh run rerun <run id> --failed`; it adds the files to the same release | `gh release delete linux-v0.1.0-alpha18 -R MemerGamer/Creel --cleanup-tag --yes`, then as in step 3 |
| 5, `creel-bin` | `linuxfiles-bin` stays at alpha17 and works | Fix the recipe, raise `pkgrel`, push again | Leave `linuxfiles-bin` alone and ask for the deletion of `creel-bin` on its AUR page |
| 5, last `linuxfiles-bin` | Updates move to `creel-bin` | Fix it, raise `pkgrel`, push again | In its clone: `git revert HEAD`, add `epoch=1` to the PKGBUILD, `makepkg --printsrcinfo > .SRCINFO`, commit, push |
| 6, Nix | The flake still gives alpha17, which works under the new name | Repeat the step | Close the pull request |

Once `creel-bin` is online, stay on the new name and fix forward with a new alpha.

One user can go back to alpha17 at any time: quit Creel and install alpha17 again (its release files; on Arch the alpha17 commit of the `linuxfiles-bin` AUR repository with `makepkg -si`, and agree to remove `creel-bin`). LinuxFiles then uses its old folders, which Creel did not change. What was changed in Creel stays in the folders of Creel.
