#!/usr/bin/env bash
# Installs QEMU's user-mode emulation of s390x and registers it with binfmt_misc, so Docker can run the s390x
# container of tests/test-big-endian.sh. For the GitHub workflows (Ubuntu, sudo without a password).
#
# It's QEMU 11.1.4, Debian's build (from trixie-backports; it's statically linked, so it runs on Ubuntu). The QEMU
# of Ubuntu 26.04 (10.2.1) and of docker/setup-qemu-action's default image (tonistiigi/binfmt:latest, 10.2.3) stop the
# Mono VM of .NET on s390x when it computes the remainder of two doubles (x % y, Math.IEEERemainder), eg. when
# Roslyn compiles a VB constant. The file comes from snapshot.debian.org, which keeps every version (deb.debian.org
# removes the old ones), and its hash is checked.
set -euo pipefail

url='https://snapshot.debian.org/archive/debian/20261216T145523Z/pool/main/q/qemu/qemu-user_11.1.4%2Bds-1~bpo13%2B2_amd64.deb'
sha256=e08ebdb30d8f598fc4f2d0055269a2bd4bac42c6d93f3379d73cb0520f29e284
interpreter=/usr/local/bin/qemu-s390x-static

tmp=$(mktemp -d)
curl -fsSL --retry 5 -o "$tmp/qemu-user.deb" "$url"
echo "$sha256  $tmp/qemu-user.deb" | sha256sum -c -
dpkg-deb -x "$tmp/qemu-user.deb" "$tmp/files"
sudo install -m 755 "$tmp/files/usr/bin/qemu-s390x" "$interpreter"

# Debian's registration (the ELF header of an s390x program, and the flags OPF) with this interpreter. F: the kernel
# opens the interpreter now, so it's also used in a container, which doesn't have the file.
conf=$(sed "s|:/usr/bin/qemu-s390x:|:$interpreter:|" "$tmp/files/usr/share/qemu/binfmt.d/qemu-s390x.conf")
if [[ "$conf" != *":$interpreter:"* ]]; then
	echo "Unexpected registration: $conf" >&2
	exit 1
fi
mountpoint -q /proc/sys/fs/binfmt_misc || sudo mount -t binfmt_misc binfmt_misc /proc/sys/fs/binfmt_misc
# Another s390x interpreter that is already registered is replaced
if [ -e /proc/sys/fs/binfmt_misc/qemu-s390x ]; then
	echo -1 | sudo tee /proc/sys/fs/binfmt_misc/qemu-s390x > /dev/null
fi
printf '%s' "$conf" | sudo tee /proc/sys/fs/binfmt_misc/register > /dev/null

cat /proc/sys/fs/binfmt_misc/qemu-s390x
"$interpreter" --version | head -n 1
rm -rf "$tmp"
