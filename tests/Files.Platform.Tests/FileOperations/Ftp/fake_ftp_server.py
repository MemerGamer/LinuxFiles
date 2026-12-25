#!/usr/bin/env python3
# Copyright (c) Files Community
# Licensed under the MIT License.
"""A small FTP server for FtpServerTests, reachable from this computer only.

Usage: fake_ftp_server.py FOLDER PORT [--log FILE]
The tests change what it does with files next to the folder:
  FOLDER.quota       holds the number of bytes that fit on the server
  FOLDER.late        an upload that does not fit is cut off only when it is complete
  FOLDER.slow        uploads arrive half a second later
  FOLDER.no-replace  a file cannot be renamed over an existing one
  FOLDER.offline     every connection is dropped
"""
import argparse
import os
import socket
import socketserver
import time

arguments = argparse.ArgumentParser()
arguments.add_argument("folder")
arguments.add_argument("port", type=int)
arguments.add_argument("--log")
options = arguments.parse_args()
root = os.path.realpath(options.folder)


def is_set(name):
    return os.path.exists(f"{root}.{name}")


def quota():
    try:
        with open(root + ".quota") as file:
            return int(file.read())
    except (OSError, ValueError):
        return None


def used():
    return sum(os.path.getsize(os.path.join(folder, name)) for folder, _, names in os.walk(root) for name in names)


class Session(socketserver.StreamRequestHandler):
    def reply(self, text):
        self.note("  -> " + text)
        self.wfile.write((text + "\r\n").encode())

    def note(self, text):
        if options.log:
            with open(options.log, "a") as log:
                log.write(text + "\n")

    def resolve(self, name):
        path = os.path.normpath(os.path.join("/", self.folder, name))
        return path, os.path.join(root, path.lstrip("/"))

    def connect(self):
        connection, _ = self.data.accept()
        self.data.close()
        self.data = None
        return connection

    def listing(self, path):
        entries = [path] if os.path.isfile(path) else [os.path.join(path, name) for name in sorted(os.listdir(path))]
        for entry in entries:
            stat = os.lstat(entry)
            kind = "d" if os.path.isdir(entry) else "-"
            when = time.strftime("%b %d %H:%M", time.gmtime(stat.st_mtime))
            yield f"{kind}rw-r--r-- 1 ftp ftp {stat.st_size} {when} {os.path.basename(entry)}\r\n"

    def handle(self):
        self.folder = "/"
        self.data = None
        rename = None
        if is_set("offline"):
            return
        self.reply("220 test server")
        for line in self.rfile:
            if is_set("offline"):
                return
            line = line.decode().rstrip("\r\n")
            self.note(line)
            command, _, argument = line.partition(" ")
            command = command.upper()
            path, real = self.resolve(argument)
            try:
                if command == "USER":
                    self.reply("331 password")
                elif command == "PASS":
                    self.reply("230 welcome")
                elif command == "SYST":
                    self.reply("215 UNIX Type: L8")
                elif command == "FEAT":
                    self.reply("211-Features\r\n EPSV\r\n SIZE\r\n UTF8\r\n211 End")
                elif command in ("TYPE", "OPTS", "NOOP"):
                    self.reply("200 ok")
                elif command == "PWD":
                    self.reply(f'257 "{self.folder}"')
                elif command == "CWD":
                    if os.path.isdir(real):
                        self.folder = path
                        self.reply("250 ok")
                    else:
                        self.reply("550 no such folder")
                elif command in ("EPSV", "PASV"):
                    self.data = socket.create_server(("127.0.0.1", 0))
                    port = self.data.getsockname()[1]
                    self.reply(f"229 Entering Extended Passive Mode (|||{port}|)" if command == "EPSV"
                               else f"227 Entering Passive Mode (127,0,0,1,{port >> 8},{port & 255})")
                elif command == "LIST":
                    argument = " ".join(word for word in argument.split(" ") if not word.startswith("-"))
                    lines = "".join(self.listing(self.resolve(argument)[1]))
                    self.reply("150 listing")
                    with self.connect() as connection:
                        connection.sendall(lines.encode())
                    self.reply("226 done")
                elif command == "SIZE":
                    self.reply(f"213 {os.path.getsize(real)}" if os.path.isfile(real) else "550 not a file")
                elif command == "RETR":
                    with open(real, "rb") as file:
                        self.reply("150 sending")
                        with self.connect() as connection:
                            connection.sendfile(file)
                    self.reply("226 done")
                elif command == "STOR":
                    file = open(real, "wb")
                    self.reply("150 send")
                    full = False
                    with file, self.connect() as connection:
                        if is_set("slow"):
                            time.sleep(0.5)
                        while block := connection.recv(65536):
                            if is_set("offline"):
                                return
                            limit = None if is_set("late") else quota()
                            room = len(block) if limit is None else max(0, limit - used())
                            full |= room < len(block)
                            file.write(block[:room])
                            file.flush()
                    if is_set("late"):
                        time.sleep(0.5)
                        if (excess := used() - quota()) > 0:
                            os.truncate(real, max(0, os.path.getsize(real) - excess))
                            full = True
                    self.reply("452 the server is full" if full else "226 stored")
                elif command == "DELE":
                    os.unlink(real)
                    self.reply("250 deleted")
                elif command == "MKD":
                    os.mkdir(real)
                    self.reply(f'257 "{path}"')
                elif command == "RMD":
                    os.rmdir(real)
                    self.reply("250 deleted")
                elif command == "RNFR":
                    os.lstat(real)
                    rename = real
                    self.reply("350 to what?")
                elif command == "RNTO":
                    if os.path.exists(real) and is_set("no-replace"):
                        self.reply("553 the file exists")
                    else:
                        os.rename(rename, real)
                        self.reply("250 renamed")
                elif command == "QUIT":
                    self.reply("221 bye")
                    return
                else:
                    self.reply("502 not known")
            except OSError as error:
                self.reply("550 " + error.strerror)


class Server(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True


with Server(("127.0.0.1", options.port), Session) as server:
    server.serve_forever()
