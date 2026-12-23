FROM alpine:3.22
RUN apk add --no-cache vsftpd
RUN adduser -D -h /home/ftpuser ftpuser && echo "ftpuser:ftp-pass-1" | chpasswd \
 && head -c 1234 /dev/zero > /home/ftpuser/seed.bin \
 && touch -d "2020-01-02 03:04:05" /home/ftpuser/seed.bin \
 && chown -R ftpuser:ftpuser /home/ftpuser
COPY vsftpd.conf /etc/vsftpd/vsftpd.conf
RUN mkdir -p /var/empty
EXPOSE 21
CMD ["vsftpd", "/etc/vsftpd/vsftpd.conf"]
