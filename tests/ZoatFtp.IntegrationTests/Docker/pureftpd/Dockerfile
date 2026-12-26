# Debian's package is the full build; Alpine's is built without NOOP, FEAT and other commands.
FROM debian:bookworm-slim
RUN apt-get update \
 && apt-get install -y --no-install-recommends pure-ftpd \
 && rm -rf /var/lib/apt/lists/*
RUN useradd -r -d /nonexistent -s /usr/sbin/nologin ftp \
 && useradd -m -d /home/ftpuser -s /bin/sh ftpuser && echo "ftpuser:ftp-pass-1" | chpasswd \
 && head -c 1234 /dev/zero > /home/ftpuser/seed.bin \
 && touch -d "2020-01-02 03:04:05" /home/ftpuser/seed.bin \
 && chown -R ftpuser:ftpuser /home/ftpuser
EXPOSE 21
CMD ["pure-ftpd", "-l", "unix", "-A", "-E", "-W", "-p", "31100:31109"]
