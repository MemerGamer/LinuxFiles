#!/usr/bin/env python3
# Asks the app window to close the way a window manager does (WM_DELETE_WINDOW). DISPLAY is the private display.
import ctypes
import subprocess

x11 = ctypes.CDLL("libX11.so.6")
x11.XOpenDisplay.restype = ctypes.c_void_p
x11.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
x11.XInternAtom.restype = ctypes.c_ulong
x11.XSendEvent.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_long, ctypes.c_void_p]
x11.XSync.argtypes = [ctypes.c_void_p, ctypes.c_int]


class ClientMessage(ctypes.Structure):
    _fields_ = [("type", ctypes.c_int), ("serial", ctypes.c_ulong), ("send_event", ctypes.c_int), ("display", ctypes.c_void_p),
                ("window", ctypes.c_ulong), ("message_type", ctypes.c_ulong), ("format", ctypes.c_int), ("data", ctypes.c_long * 5),
                ("padding", ctypes.c_long * 24)]


window = int(subprocess.run(["xdotool", "search", "--class", "Creel"], check=True, capture_output=True, text=True).stdout.split()[-1])
display = x11.XOpenDisplay(None)
event = ClientMessage(type=33, display=display, window=window, message_type=x11.XInternAtom(display, b"WM_PROTOCOLS", 0), format=32)
event.data[0] = x11.XInternAtom(display, b"WM_DELETE_WINDOW", 0)
x11.XSendEvent(display, window, 0, 0, ctypes.byref(event))
x11.XSync(display, 0)
print(f"asked window {window} to close")
