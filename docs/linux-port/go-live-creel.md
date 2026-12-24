# Go-live checklist: LinuxFiles becomes Creel

The commands to publish the rename, in order. The rename pull request is [#344](https://github.com/MemerGamer/LinuxFiles/pull/344). Do the steps on one day: between step 2 and step 4 the links in the README point to a release that does not exist yet.

**Never create a new repository called `MemerGamer/LinuxFiles`.** GitHub sends the old address to the new one only as long as nothing else has that name. Installed LinuxFiles versions load their release notes from the old address, and the AUR recipe and the Nix flake of alpha17 download from it.

## 0. Before

- [ ] #344 is green and reviewed.
- [ ] Try the packages of the pull request by hand (artifacts of its "Nightly" and "Package Linux" runs): start with real LinuxFiles settings, check settings, tags, a saved FTP password, and that folders still open in the app.
- [ ] If the release is not on 2026-12-24, change the date in `CHANGELOG.md` and in the first `<release>` of `packaging/linux/io.github.memergamer.Creel.metainfo.xml`.

## 1. Announce it on #244

```sh
gh issue comment 244 -R MemerGamer/LinuxFiles --body "LinuxFiles is called Creel from today, with the app id io.github.memergamer.Creel. The repository moves to MemerGamer/Creel; old links keep working. The first release with the new name takes over your settings: https://github.com/MemerGamer/Creel/blob/main/docs/linux-port/rename-to-creel.md"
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
git remote set-url origin https://github.com/MemerGamer/Creel.git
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
gh run list -R MemerGamer/Creel -w "Package Linux" -L 1      # shows the run id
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
makepkg --printsrcinfo | diff - .SRCINFO && makepkg -s        # builds, does not install
git add PKGBUILD .SRCINFO && git commit -m "Creel 0.1.0-alpha18, replaces linuxfiles-bin"
git push origin HEAD:master
```

Then the last `linuxfiles-bin`, which only pulls in `creel-bin`. Do not push it before `creel-bin` is online.

```sh
cd ~/Documents/aur/linuxfiles-bin
for f in PKGBUILD .SRCINFO linuxfiles-bin.install; do
  gh api "repos/MemerGamer/Creel/contents/packaging/linux/aur/linuxfiles-bin/$f?ref=linux-v0.1.0-alpha18" -H "Accept: application/vnd.github.raw" > "$f"
done
makepkg --printsrcinfo | diff - .SRCINFO
git add PKGBUILD .SRCINFO linuxfiles-bin.install && git commit -m "Moved to creel-bin"
git push aur HEAD:master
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

- [ ] Edit the posts that announce LinuxFiles: Reddit (r/linuxapps, r/unoplatform) and the pinned text of the GitHub Discussions, if any. Old GitHub links work without a change.
- [ ] Add a line on top of the alpha17 release: `gh release edit linux-v0.1.0-alpha17 -R MemerGamer/Creel --notes-file <file>`, with the text "LinuxFiles is called Creel now. The newest release is on https://github.com/MemerGamer/Creel/releases" above the old notes (`gh release view linux-v0.1.0-alpha17 -R MemerGamer/Creel --json body -q .body`).
- [ ] Leave #161 open.
- [ ] After about a month, ask on the AUR page of `linuxfiles-bin` (*Submit Request*, type *Merge*) to merge it into `creel-bin`.

## If something goes wrong

- Before step 4 everything can go back: `gh repo rename LinuxFiles -R MemerGamer/Creel --yes` and revert the merge.
- After step 4 stay on the new name and fix forward with a new alpha. Users can go back to alpha17 at any time, because its settings folders are untouched.
