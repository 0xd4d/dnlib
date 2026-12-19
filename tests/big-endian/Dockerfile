# .NET on a big-endian CPU (s390x), for test-big-endian.sh. Docker runs it with QEMU's user-mode emulation.
# Ubuntu has .NET packages for s390x. The digest is the one of the tag (the list of the images of all CPUs,
# which is what Dependabot updates it to): test-big-endian.sh asks for the s390x image with --platform.
FROM ubuntu:26.04@sha256:a8417def3fc37c2d8cf513fe69ef871d415a45a27847779fae461c5047710edd
# Downloads are tried again if they fail: the image is built in every run of the workflows
RUN apt-get -o Acquire::Retries=5 update && apt-get -o Acquire::Retries=5 install -y --no-install-recommends dotnet-runtime-10.0 && rm -rf /var/lib/apt/lists/*
