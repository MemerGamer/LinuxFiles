{
  description = "Creel: a file manager, unofficial Linux port of Files (called LinuxFiles before)";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs = { self, nixpkgs }:
    let
      # Only the x86_64 self-contained release tarball is published.
      system = "x86_64-linux";
      pkgs = import nixpkgs { inherit system; overlays = [ self.overlays.default ]; };
    in
    {
      overlays.default = final: prev: {
        linuxfiles = final.creel; # the earlier name
        creel = final.callPackage
          ({ lib, stdenv, fetchurl, autoPatchelfHook, makeWrapper
           , fontconfig, freetype, libGL, libx11, libxcursor, libxrandr, libxi, libxext
           , wayland, libxkbcommon
           , icu, openssl, zlib, krb5, glib
           , mpv-unwrapped, webkitgtk_4_1, gtk3, cairo, bubblewrap, xdg-dbus-proxy
           , enableRootActions ? false }:
            let
              # version and both hashes are rewritten by scripts/linux/update-nix-flake.sh
              version = "0.1.0-alpha17";
              # The releases up to alpha17 are called LinuxFiles, in their files and inside the app.
              # After the pin moved to a Creel release, `legacy` can go.
              legacy = version == "0.1.0-alpha17";
              name = if legacy then "linuxfiles" else "creel";
              id = "io.github.memergamer.${if legacy then "LinuxFiles" else "Creel"}";
              asset = if legacy then "files" else "creel";
              base = "https://github.com/MemerGamer/Creel/releases/download/linux-v${version}";
              app = fetchurl {
                url = "${base}/${asset}-linux-x64.tar.gz";
                hash = "sha256-9QgJ24yk4FJDkicAv9382vOcE6eIC5O276PE7nJwYSs=";
              };
              packaging = fetchurl {
                url = "${base}/${asset}-packaging.tar.gz";
                hash = "sha256-ncA5ciswS+29Y0SDMgcG1N8Yqu40taSIB2B6MVrHVTs=";
              };
              # Opened with dlopen at runtime, so autoPatchelf cannot discover them; added to every ELF file's runpath.
              runtimeLibs = [
                fontconfig freetype libGL libx11 libxcursor libxrandr libxi libxext
                wayland libxkbcommon
                icu openssl zlib krb5 glib
                mpv-unwrapped webkitgtk_4_1 gtk3 cairo
              ];
            in
            stdenv.mkDerivation {
              pname = "creel";
              inherit version;
              # Alpha3 includes NixOS deployment-manifest and elevation-wrapper discovery.
              passthru.supportsNixRootActions = true;
              # The names the app looks for; the NixOS module builds its paths from them.
              passthru.rootActionNames = { inherit name id; };

              dontUnpack = true;
              dontConfigure = true;
              dontBuild = true;
              # Stripping breaks the self-contained .NET binaries.
              dontStrip = true;

              nativeBuildInputs = [ autoPatchelfHook makeWrapper ];
              buildInputs = [ stdenv.cc.cc.lib fontconfig.lib zlib ];
              # The CoreCLR tracing provider needs LTTng, which the app never uses.
              autoPatchelfIgnoreMissingDeps = [ "liblttng-ust.so.0" ];
              # Appended to every ELF file so dlopen from any of them resolves (not exported via the environment).
              appendRunpaths = map (l: "${lib.getLib l}/lib") runtimeLibs;

              installPhase = ''
                runHook preInstall

                mkdir app packaging
                tar -xzf ${app} -C app --strip-components=1
                tar -xzf ${packaging} -C packaging

                mkdir -p $out/lib/${name} $out/bin
                cp -a app/. $out/lib/${name}/
                # Keep the AOT helper so autoPatchelf patches its loader and dependencies too.
                test -x $out/lib/${name}/elevation-helper/files-elevation-helper
                ${if enableRootActions then ''
                  rm -f $out/lib/${name}/.root-actions-disabled
                  install -Dm644 ${./packaging/linux/io.github.memergamer.Creel.root-actions.policy} \
                    $out/share/polkit-1/actions/${id}.root-actions.policy
                  sed -i 's/io\.github\.memergamer\.Creel/${id}/g' $out/share/polkit-1/actions/${id}.root-actions.policy
                  substituteInPlace $out/share/polkit-1/actions/${id}.root-actions.policy \
                    --replace-fail /usr/lib/creel/files-elevation-helper \
                    $out/lib/${name}/elevation-helper/files-elevation-helper
                '' else ''
                  touch $out/lib/${name}/.root-actions-disabled
                ''}
                # No library environment: it would leak into programs the app starts.
                # The HTML snapshot helper checks that both sandbox tools are on PATH.
                makeWrapper $out/lib/${name}/Files $out/bin/creel \
                  --suffix PATH : "${lib.makeBinPath [ bubblewrap xdg-dbus-proxy ]}"
                ln -s creel $out/bin/files

                install -Dm644 packaging/linux/${id}.desktop $out/share/applications/${id}.desktop
                # Off by default: the portal only uses it when portals.conf selects it.
                # Releases up to alpha17 do not have these files (nor the picker).
                if [ -f packaging/linux/${name}.portal ]; then
                  install -Dm644 packaging/linux/${name}.portal $out/share/xdg-desktop-portal/portals/${name}.portal
                  install -Dm644 packaging/linux/org.freedesktop.impl.portal.desktop.${name}.service \
                    $out/share/dbus-1/services/org.freedesktop.impl.portal.desktop.${name}.service
                  substituteInPlace $out/share/dbus-1/services/org.freedesktop.impl.portal.desktop.${name}.service \
                    --replace-fail /usr/bin/creel $out/bin/creel
                fi
                # Hidden entries under the earlier name: file associations, pinned launchers and portals.conf keep working.
                if [ -d packaging/linux/compat ]; then
                  install -Dm644 -t $out/share/applications packaging/linux/compat/*.desktop
                  install -Dm644 -t $out/share/xdg-desktop-portal/portals packaging/linux/compat/*.portal
                fi
                install -Dm644 packaging/linux/${id}.metainfo.xml $out/share/metainfo/${id}.metainfo.xml
                for s in 16 24 32 48 64 128 256 512; do
                  install -Dm644 packaging/linux/icons/hicolor/''${s}x''${s}/apps/${id}.png \
                    $out/share/icons/hicolor/''${s}x''${s}/apps/${id}.png
                done
                install -Dm644 packaging/LICENSE-MIT $out/share/licenses/creel/LICENSE-MIT

                runHook postInstall
              '';

              meta = {
                description = "Unofficial Linux port of Files, a modern file manager (prebuilt release)";
                homepage = "https://github.com/MemerGamer/Creel";
                license = lib.licenses.mit;
                platforms = [ "x86_64-linux" ];
                sourceProvenance = [ lib.sourceTypes.binaryNativeCode ];
                mainProgram = "creel";
              };
            })
          { };
      };

      nixosModules.default = { config, lib, pkgs, options, ... }:
        let
          cfg = config.programs.creel;
          package = cfg.package.override { enableRootActions = cfg.rootActions; };
          names = package.passthru.rootActionNames or { name = "creel"; id = "io.github.memergamer.Creel"; };
          helper = "${package}/lib/${names.name}/elevation-helper/files-elevation-helper";
          policy = "${package}/share/polkit-1/actions/${names.id}.root-actions.policy";
        in
        {
          # programs.linuxfiles was the name of these options before.
          imports = map
            (option: lib.mkRenamedOptionModule [ "programs" "linuxfiles" option ] [ "programs" "creel" option ])
            [ "enable" "package" "rootActions" ];
          options.programs.creel = {
            enable = lib.mkEnableOption "Creel";
            package = lib.mkOption {
              type = lib.types.package;
              default = self.packages.${pkgs.stdenv.hostPlatform.system}.creel;
              description = "Creel package accepting the enableRootActions override.";
            };
            rootActions = lib.mkEnableOption "polkit-authenticated Creel root operations";
          };
          config = lib.mkIf cfg.enable (lib.mkMerge [
            {
              environment.systemPackages = [ package ];
              assertions = [{
                assertion = !cfg.rootActions || (package.passthru.supportsNixRootActions or false);
                message = "programs.creel.rootActions requires a runtime with NixOS deployment-manifest and elevation-wrapper discovery (passthru.supportsNixRootActions = true). Disable rootActions or select a compatible package.";
              }];
            }
            (lib.mkIf cfg.rootActions (lib.mkMerge [
              {
                security.polkit.enable = true;
                environment.etc."${names.name}/root-actions".text = "${helper}\n${policy}\n";
              }
              # Older nixpkgs creates pkexec with polkit.enable; newer revisions gate it separately.
              (if options.security.polkit ? enablePkexecWrapper then {
                security.polkit.enablePkexecWrapper = true;
              } else {
                security.wrappers.pkexec = {
                  source = "${pkgs.polkit.bin}/bin/pkexec";
                  owner = "root";
                  group = "root";
                  setuid = true;
                };
              })
            ]))
          ]);
        };

      checks.${system}.root-actions-module =
        let
          compatible = self.packages.${system}.creel;
          unsupported = nixpkgs.lib.nixosSystem {
            inherit system;
            modules = [ self.nixosModules.default {
              programs.creel.enable = true;
              programs.creel.rootActions = true;
              programs.creel.package = compatible.overrideAttrs (old: {
                passthru = (old.passthru or { }) // { supportsNixRootActions = false; };
              });
            } ];
          };
          unmarked = nixpkgs.lib.nixosSystem {
            inherit system;
            modules = [ self.nixosModules.default {
              programs.creel.enable = true;
              programs.creel.rootActions = true;
              programs.creel.package = compatible.overrideAttrs (old: {
                passthru = builtins.removeAttrs old.passthru [ "supportsNixRootActions" ];
              });
            } ];
          };
          capabilityAssertion = evaluated:
            nixpkgs.lib.findFirst
              (entry: nixpkgs.lib.hasPrefix "programs.creel.rootActions requires" entry.message)
              (throw "Missing root-actions runtime assertion") evaluated.config.assertions;
          enabled = nixpkgs.lib.nixosSystem {
            inherit system;
            modules = [ self.nixosModules.default {
              programs.creel.enable = true;
              programs.creel.rootActions = true;
              programs.creel.package = compatible;
            } ];
          };
          disabled = nixpkgs.lib.nixosSystem {
            inherit system;
            modules = [ self.nixosModules.default { programs.creel.enable = true; } ];
          };
          # A configuration written for the earlier name.
          renamed = nixpkgs.lib.nixosSystem {
            inherit system;
            modules = [ self.nixosModules.default {
              programs.linuxfiles.enable = true;
              programs.linuxfiles.rootActions = true;
              programs.linuxfiles.package = compatible;
            } ];
          };
          # Pick our package explicitly; other modules also add system packages.
          package = compatible.override { enableRootActions = true; };
          inherit (compatible.passthru.rootActionNames) name id;
        in
        assert !(capabilityAssertion unsupported).assertion;
        assert !(capabilityAssertion unmarked).assertion;
        assert (capabilityAssertion enabled).assertion;
        assert (capabilityAssertion disabled).assertion;
        assert enabled.config.security.polkit.enable;
        assert enabled.config.security.wrappers.pkexec.setuid;
        assert enabled.config.environment.etc."${name}/root-actions".text ==
          "${package}/lib/${name}/elevation-helper/files-elevation-helper\n${package}/share/polkit-1/actions/${id}.root-actions.policy\n";
        assert renamed.config.environment.etc."${name}/root-actions".text ==
          enabled.config.environment.etc."${name}/root-actions".text;
        assert !(disabled.config.environment.etc ? "${name}/root-actions");
        assert !disabled.config.security.polkit.enable;
        pkgs.runCommand "creel-root-actions-layout" { } ''
          test -x ${package}/lib/${name}/elevation-helper/files-elevation-helper
          test ! -e ${package}/lib/${name}/.root-actions-disabled
          grep -F '<annotate key="org.freedesktop.policykit.exec.path">${package}/lib/${name}/elevation-helper/files-elevation-helper</annotate>' \
            ${package}/share/polkit-1/actions/${id}.root-actions.policy
          test -e ${self.packages.${system}.creel}/lib/${name}/.root-actions-disabled
          touch $out
        '';

      packages.${system} = {
        creel = pkgs.creel;
        linuxfiles = pkgs.creel; # the earlier name
        default = pkgs.creel;
      };

      apps.${system}.default = {
        type = "app";
        program = "${pkgs.creel}/bin/creel";
      };
    };
}
