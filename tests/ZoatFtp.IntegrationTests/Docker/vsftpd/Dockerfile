# Debian's vsftpd. The Alpine (musl) build segfaulted (exit 139) on GitHub's amd64 runners after a few connections
# although it ran cleanly on arm64, so the reference build is used instead.
FROM debian:bookworm-slim
RUN apt-get update \
 && apt-get install -y --no-install-recommends vsftpd \
 && rm -rf /var/lib/apt/lists/*
RUN useradd -m -d /home/ftpuser -s /bin/sh ftpuser && echo "ftpuser:ftp-pass-1" | chpasswd \
 && head -c 1234 /dev/zero > /home/ftpuser/seed.bin \
 && touch -d "2020-01-02 03:04:05" /home/ftpuser/seed.bin \
 && chown -R ftpuser:ftpuser /home/ftpuser \
 && mkdir -p /var/run/vsftpd/empty /var/log/vsftpd
COPY vsftpd.conf /etc/vsftpd.conf
EXPOSE 21
CMD ["vsftpd", "/etc/vsftpd.conf"]
