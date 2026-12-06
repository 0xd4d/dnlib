# Mono for the "mono" leg of coverage.sh in CI (see mono.sh). Ubuntu's Mono packages (6.8, and 6.12 of
# mono-project.com) can't be used: their coverage profiler corrupts memory and Mono crashes when it starts,
# even with a "hello world" program. Arch Linux's Mono 6.12 works.
FROM archlinux:base@sha256:2c5ac1ad1892a11f26b77c0de62d15556ab4b11e97c166db9706f13e35ab77a7
RUN pacman -Syu --noconfirm mono && pacman -Scc --noconfirm
