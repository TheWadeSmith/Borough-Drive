"""Borough Drive's two-player, invite-authenticated transport."""
import certifi
import os
import hmac
import re
import sys
import threading
import time

os.environ["AUTOBAHN_USE_NVX"] = "0"

from twisted.internet import defer, endpoints, protocol, reactor, ssl, task
from zope.interface import implementer
from wormhole._interfaces import ITorManager
from twisted.internet.error import ConnectionClosed
from wormhole import create, errors
from wormhole._wordlist import raw_words
from wormhole.cli.public_relay import MAILBOX_RELAY, TRANSIT_RELAY
from wormhole.transit import TransitReceiver, TransitSender

APP = "borough-drive/private-drive/v1"
ALPHABET = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"
WORDS = [[raw_words[f"{i:02X}"][column].lower() for i in range(256)] for column in (1, 0)]


@implementer(ITorManager)
class MailboxEndpoint:
    # Supply the standard TLS endpoint explicitly in the frozen Windows runtime.
    def stream_via(self, hostname, port, tls=False):
        if not tls:
            raise ValueError("The private mailbox requires TLS")
        endpoint = endpoints.HostnameEndpoint(reactor, hostname, port)
        return endpoints.wrapClientTLS(ssl.optionsForClientTLS(hostname), endpoint)


def short_code(code):
    plate, *words = code.split("-")
    # Five base32 characters carry the relay slot and the standard two-word PAKE secret.
    slot = int(plate) - 1
    if not 0 <= slot < 512:
        raise OverflowError("Room slot exceeds the five-character invite space")
    first, second = (WORDS[i].index(word) for i, word in enumerate(words))
    packed = ((first * 256 + second) << 9) | slot
    return "".join(ALPHABET[(packed >> shift) & 31] for shift in (20, 15, 10, 5, 0))


def long_code(value):
    value = value.upper()
    if len(value) == 5:
        packed = 0
        for digit in value:
            packed = packed * 32 + ALPHABET.index(digit)
        slot = (packed & 511) + 1
        return f"{slot}-{WORDS[0][packed >> 17]}-{WORDS[1][(packed >> 9) & 255]}"
    # A friend can still paste an unexpired invite from the previous release.
    match = re.fullmatch(r"([1-9][0-9]{0,7})-([2-9A-HJ-NP-Z]{4})-?([2-9A-HJ-NP-Z]{3})", value.upper())
    if not match:
        raise ValueError()
    number = 0
    for digit in match[2] + match[3]:
        number = number * 32 + ALPHABET.index(digit)
    data = number.to_bytes(4, "big")
    return "-".join([match[1]] + [WORDS[i % 2][byte] for i, byte in enumerate(data)])


def emit(value):
    print(value, flush=True)


class LocalGame(protocol.Protocol):
    """Authenticate the local game before handing it the encrypted stream."""
    accepted = False

    def connectionMade(self):
        self.prefix = bytearray()
        self.deadline = reactor.callLater(3, self.transport.abortConnection)

    def dataReceived(self, data):
        room = self.factory.room
        if not self.accepted:
            needed = len(room.secret) - len(self.prefix)
            self.prefix.extend(data[:needed])
            data = data[needed:]
            if len(self.prefix) < len(room.secret):
                return
            self.deadline.cancel()
            if room.game or not hmac.compare_digest(self.prefix, room.secret):
                self.transport.abortConnection()
                return
            room.game = self
            self.accepted = True
            room.listener.stopListening()
            self.transport.setTcpNoDelay(True)
            room.pipe.transport.registerProducer(self.transport, True)
            self.transport.registerProducer(room.pipe.transport, True)
            for record in room.early:
                self.transport.write(record)
            room.early.clear()
        if data:
            room.sent += len(data)
            room.pipe.send_record(b"D" + data)

    def connectionLost(self, reason):
        if self.deadline.active():
            self.deadline.cancel()
        if self.accepted:
            self.factory.room.stop("Peer disconnected.")


class Room:
    def __init__(self, role, version, secret):
        self.host = role == "host"
        self.version = version
        self.secret = secret.encode("ascii")
        self.game = self.pipe = self.listener = None
        self.early = []
        self.queued = self.sent = self.received = 0
        self.started = 0
        self.closed = False
        self.mailbox = None

    def stop(self, message=None):
        if self.closed:
            return
        self.closed = True
        if self.started:
            emit(f"STATS {self.sent} {self.received} {time.monotonic()-self.started:.1f}")
        if message:
            emit("END " + message)
        if self.pipe:
            self.pipe.close()
        if self.mailbox:
            self.mailbox.close().addBoth(lambda _: None)
        reactor.callLater(0.15, reactor.stop)

    def control(self, cmd):
        if self.closed:
            return
        if cmd == "QUIT":
            self.stop()
        elif self.pipe and (cmd == "LOBBY" or cmd == "LAUNCH" and self.host):
            self.pipe.send_record(cmd.encode("ascii"))
            emit(cmd)

    @defer.inlineCallbacks
    def run(self, code):
        phase = "service"
        try:
            worm = self.mailbox = create(APP, MAILBOX_RELAY, reactor, tor=MailboxEndpoint(), versions={"drive": self.version, "host": self.host})
            yield worm.get_welcome().addTimeout(15, reactor)
            if self.host:
                worm.allocate_code(2)
                code = yield worm.get_code().addTimeout(10, reactor)
                try:
                    invite = short_code(code)
                except OverflowError:
                    self.stop("Invite service is busy. Please try hosting again.")
                    return
                emit("CODE " + invite)
            else:
                worm.set_code(long_code(code))
            phase = "invite"
            remote = yield worm.get_versions().addTimeout(600 if self.host else 15, reactor)
            if remote.get("drive") != self.version:
                self.stop("Game versions differ. Both players need the same build.")
                return
            if remote.get("host") == self.host:
                self.stop("Invalid invite. Ask the host for a new code.")
                return
            phase = "relay"
            transit = (TransitSender if self.host else TransitReceiver)(TRANSIT_RELAY, no_listen=True, reactor=reactor)
            transit.set_transit_key(worm.derive_key(APP + "/transit", transit.TRANSIT_KEY_LENGTH))
            yield transit.get_connection_hints()
            self.pipe = yield transit.connect().addTimeout(30, reactor)
            worm.close().addBoth(lambda _: None)
            self.mailbox = None
            factory = protocol.Factory.forProtocol(LocalGame)
            factory.room = self
            self.listener = reactor.listenTCP(0, factory, interface="127.0.0.1", backlog=2)
            self.started = time.monotonic()
            task.LoopingCall(lambda: emit(f"STATS {self.sent} {self.received} {time.monotonic()-self.started:.1f}")).start(10, now=False)
            emit(f"READY {self.listener.getHost().port}")
            while not self.closed:
                record = yield self.pipe.receive_record()
                if record.startswith(b"D") and 1 < len(record) <= 262145:
                    data = record[1:]
                    self.received += len(data)
                    if self.game:
                        self.game.transport.write(data)
                    else:
                        self.queued += len(data)
                        if self.queued > 1048576:
                            raise ValueError()
                        self.early.append(data)
                elif record == b"LOBBY" or record == b"LAUNCH" and not self.host:
                    emit(record.decode("ascii"))
                else:
                    raise ValueError()
        except (errors.WrongPasswordError, errors.CrowdedError):
            self.stop("Invite is incorrect, already used or full. Ask for a new code.")
        except (ValueError, OverflowError):
            self.stop("Invalid invite or incompatible room.")
        except Exception as exc:
            if not self.closed:
                # Log only the failure type; invite credentials never enter player logs.
                print(type(exc).__name__, file=sys.stderr, flush=True)
                if self.started or isinstance(exc, ConnectionClosed):
                    self.stop("Friend disconnected. The private room has closed.")
                elif phase == "invite":
                    self.stop("Invite expired." if self.host else "Room closed, full or code expired. Ask for a new invite.")
                elif phase == "relay":
                    self.stop("Could not reach the game relay. Check your connection and retry.")
                else:
                    self.stop("Invite service unavailable. Check your connection and retry.")


def main():
    os.environ["SSL_CERT_FILE"] = certifi.where()
    fields = sys.stdin.readline(160).strip().split()
    if len(fields) not in (3, 4) or fields[0] not in ("host", "guest") or not re.fullmatch("[a-f0-9]{64}", fields[2]):
        return
    room = Room(*fields[:3])

    def read_commands():
        for line in sys.stdin:
            reactor.callFromThread(room.control, line.strip())
        reactor.callFromThread(room.control, "QUIT")

    threading.Thread(target=read_commands, daemon=True).start()
    reactor.callWhenRunning(room.run, fields[3] if len(fields) == 4 else "")
    reactor.run()


if __name__ == "__main__":
    main()

