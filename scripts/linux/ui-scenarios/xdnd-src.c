// Copyright (c) Files Community
// Licensed under the MIT License.
//
// A second kind of drag source for the UI scenarios: plain XDND version 5 through xlib, with no toolkit, so a drop on the Files window
// can be told apart from a quirk of one toolkit (the GTK source). It logs every XDND message and every selection request with the
// time since start, which is the evidence of who asked for the data and when.
//
//   xdnd-src [--mode normal|silent|keep] [--action copy|move|link] [--reply-delay MS] [--hold MS] [--force-drop] X Y PATH...
//
// X Y: root coordinates of the drop point. PATH: absolute file paths, offered as text/uri-list (percent-encoded).
// Modes: normal = like GTK: serve requests, release XdndSelection when XdndFinished arrives; silent = never answer a selection request;
//        keep = keep the selection and serve requests for --hold ms after XdndFinished (a source that outlives the drop).
// Exit status: 0 drop finished and accepted, 2 target did not accept or never sent XdndFinished, 3 no XDND window at X Y, 1 error.
// Build: gcc -O1 -o xdnd-src xdnd-src.c -lX11
#include <X11/Xatom.h>
#include <X11/Xlib.h>
#include <poll.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

static Display *dpy;
static Window win;
static struct timespec t0;
static Atom a_aware, a_enter, a_position, a_status, a_leave, a_drop, a_finished, a_selection, a_typelist;
static Atom a_copy, a_move, a_link, a_uri, a_targets, a_timestamp, a_multiple, a_integer;
static char *body;
static size_t body_len;
static const char *mode = "normal";
static int reply_delay_ms, served, silent_skipped;
static Time own_time;

static long now_ms(void)
{
	struct timespec t;
	clock_gettime(CLOCK_MONOTONIC, &t);
	return (t.tv_sec - t0.tv_sec) * 1000 + (t.tv_nsec - t0.tv_nsec) / 1000000;
}

static void logf_(const char *fmt, ...)
{
	va_list ap;
	printf("[+%05ldms] ", now_ms());
	va_start(ap, fmt);
	vprintf(fmt, ap);
	va_end(ap);
	printf("\n");
	fflush(stdout);
}

static const char *name(Atom a)
{
	static char buf[8][128];
	static int i;
	if (a == None)
		return "None";
	char *n = XGetAtomName(dpy, a);
	char *out = buf[i++ & 7];
	snprintf(out, 128, "%s", n ? n : "?");
	if (n)
		XFree(n);
	return out;
}

static void send_client(Window to, Atom type, long l0, long l1, long l2, long l3, long l4)
{
	XEvent ev;
	memset(&ev, 0, sizeof ev);
	ev.xclient.type = ClientMessage;
	ev.xclient.display = dpy;
	ev.xclient.window = to;
	ev.xclient.message_type = type;
	ev.xclient.format = 32;
	ev.xclient.data.l[0] = l0;
	ev.xclient.data.l[1] = l1;
	ev.xclient.data.l[2] = l2;
	ev.xclient.data.l[3] = l3;
	ev.xclient.data.l[4] = l4;
	XSendEvent(dpy, to, False, NoEventMask, &ev);
	XFlush(dpy);
}

static void answer_request(XSelectionRequestEvent *r)
{
	XEvent out;
	memset(&out, 0, sizeof out);
	out.xselection.type = SelectionNotify;
	out.xselection.requestor = r->requestor;
	out.xselection.selection = r->selection;
	out.xselection.target = r->target;
	out.xselection.time = r->time;
	out.xselection.property = None;
	Atom prop = r->property == None ? r->target : r->property;

	if (r->selection == a_selection && r->target == a_targets)
	{
		Atom t[3] = { a_targets, a_timestamp, a_uri };
		XChangeProperty(dpy, r->requestor, prop, XA_ATOM, 32, PropModeReplace, (unsigned char *)t, 3);
		out.xselection.property = prop;
	}
	else if (r->selection == a_selection && r->target == a_timestamp)
	{
		long t = (long)own_time;
		XChangeProperty(dpy, r->requestor, prop, XA_INTEGER, 32, PropModeReplace, (unsigned char *)&t, 1);
		out.xselection.property = prop;
	}
	else if (r->selection == a_selection && r->target == a_uri)
	{
		XChangeProperty(dpy, r->requestor, prop, a_uri, 8, PropModeReplace, (unsigned char *)body, (int)body_len);
		out.xselection.property = prop;
		served++;
	}
	logf_("answer SelectionNotify target=%s property=%s (%s)", name(r->target), name(out.xselection.property), out.xselection.property ? "served" : "refused");
	XSendEvent(dpy, r->requestor, False, NoEventMask, &out);
	XFlush(dpy);
}

// Handles one event; returns the XDND message type atom if it was one of ours to wait for, else None.
static Atom handle(XEvent *ev, long *data)
{
	if (ev->type == SelectionRequest)
	{
		XSelectionRequestEvent *r = &ev->xselectionrequest;
		logf_("recv SelectionRequest requestor=0x%lx selection=%s target=%s property=%s time=%lu", r->requestor, name(r->selection), name(r->target), name(r->property), r->time);
		if (strcmp(mode, "silent") == 0)
		{
			silent_skipped++;
			logf_("mode silent: no answer");
			return None;
		}
		if (reply_delay_ms > 0)
		{
			struct timespec d = { reply_delay_ms / 1000, (reply_delay_ms % 1000) * 1000000L };
			nanosleep(&d, NULL);
		}
		answer_request(r);
		return None;
	}
	if (ev->type == SelectionClear)
	{
		logf_("recv SelectionClear selection=%s", name(ev->xselectionclear.selection));
		return None;
	}
	if (ev->type == ClientMessage)
	{
		XClientMessageEvent *c = &ev->xclient;
		for (int i = 0; i < 5; i++)
			data[i] = c->data.l[i];
		if (c->message_type == a_status)
		{
			logf_("recv XdndStatus target=0x%lx accept=%ld wantPositions=%ld action=%s", data[0], data[1] & 1, (data[1] >> 1) & 1, name((Atom)data[4]));
			return a_status;
		}
		if (c->message_type == a_finished)
		{
			logf_("recv XdndFinished target=0x%lx accepted=%ld action=%s", data[0], data[1] & 1, name((Atom)data[2]));
			return a_finished;
		}
		logf_("recv ClientMessage %s", name(c->message_type));
	}
	return None;
}

// Serves events until a message of type want arrives or timeout_ms passes. Returns 1 when it arrived.
static int wait_for(Atom want, int timeout_ms, long *data)
{
	long end = now_ms() + timeout_ms;
	int fd = ConnectionNumber(dpy);
	for (;;)
	{
		while (XPending(dpy))
		{
			XEvent ev;
			XNextEvent(dpy, &ev);
			Atom got = handle(&ev, data);
			if (got != None && got == want)
				return 1;
		}
		long left = end - now_ms();
		if (left <= 0)
			return 0;
		struct pollfd p = { fd, POLLIN, 0 };
		poll(&p, 1, left > 50 ? 50 : (int)left);
	}
}

static void pump(int ms)
{
	long d[5];
	wait_for(None, ms, d);
}

static Window find_target(Window root, int x, int y)
{
	Window r, p, *kids;
	unsigned int n;
	Window found = None;
	if (!XQueryTree(dpy, root, &r, &p, &kids, &n))
		return None;
	for (unsigned int i = 0; i < n; i++) // bottom to top: the last match is the top-most
	{
		XWindowAttributes a;
		if (kids[i] == win || !XGetWindowAttributes(dpy, kids[i], &a) || a.map_state != IsViewable)
			continue;
		if (x < a.x || y < a.y || x >= a.x + a.width || y >= a.y + a.height)
			continue;
		Atom type;
		int fmt;
		unsigned long cnt, after;
		unsigned char *prop = NULL;
		if (XGetWindowProperty(dpy, kids[i], a_aware, 0, 1, False, AnyPropertyType, &type, &fmt, &cnt, &after, &prop) == Success && prop)
		{
			if (cnt > 0)
				found = kids[i];
			XFree(prop);
		}
	}
	if (kids)
		XFree(kids);
	return found;
}

static Time server_time(void)
{
	XChangeProperty(dpy, win, a_timestamp, a_integer, 32, PropModeAppend, NULL, 0);
	XFlush(dpy);
	long end = now_ms() + 1000;
	while (now_ms() < end)
	{
		XEvent ev;
		if (XCheckTypedWindowEvent(dpy, win, PropertyNotify, &ev))
			return ev.xproperty.time;
		struct timespec d = { 0, 5000000L };
		nanosleep(&d, NULL);
	}
	return CurrentTime;
}

static void append_encoded(char **buf, size_t *len, const char *path)
{
	static const char *hex = "0123456789ABCDEF";
	size_t cap = *len + strlen(path) * 3 + 16;
	*buf = realloc(*buf, cap);
	char *o = *buf + *len;
	memcpy(o, "file://", 7);
	o += 7;
	for (const unsigned char *s = (const unsigned char *)path; *s; s++)
	{
		if ((*s >= 'a' && *s <= 'z') || (*s >= 'A' && *s <= 'Z') || (*s >= '0' && *s <= '9') || strchr("-._~/", *s))
			*o++ = (char)*s;
		else
		{
			*o++ = '%';
			*o++ = hex[*s >> 4];
			*o++ = hex[*s & 15];
		}
	}
	*o++ = '\r';
	*o++ = '\n';
	*len = (size_t)(o - *buf);
}

int main(int argc, char **argv)
{
	clock_gettime(CLOCK_MONOTONIC, &t0);
	Atom action_atom = 0;
	const char *action = "copy";
	int hold_ms = 1500, force_drop = 0, i = 1;
	for (; i < argc && strncmp(argv[i], "--", 2) == 0; i++)
	{
		if (!strcmp(argv[i], "--mode") && i + 1 < argc)
			mode = argv[++i];
		else if (!strcmp(argv[i], "--action") && i + 1 < argc)
			action = argv[++i];
		else if (!strcmp(argv[i], "--reply-delay") && i + 1 < argc)
			reply_delay_ms = atoi(argv[++i]);
		else if (!strcmp(argv[i], "--hold") && i + 1 < argc)
			hold_ms = atoi(argv[++i]);
		else if (!strcmp(argv[i], "--force-drop"))
			force_drop = 1;
		else
		{
			fprintf(stderr, "unknown option %s\n", argv[i]);
			return 1;
		}
	}
	if (argc - i < 3)
	{
		fprintf(stderr, "usage: xdnd-src [options] X Y PATH...\n");
		return 1;
	}
	int x = atoi(argv[i]), y = atoi(argv[i + 1]);
	for (int k = i + 2; k < argc; k++)
		append_encoded(&body, &body_len, argv[k]);

	dpy = XOpenDisplay(NULL);
	if (!dpy)
	{
		fprintf(stderr, "no display\n");
		return 1;
	}
	a_aware = XInternAtom(dpy, "XdndAware", False);
	a_enter = XInternAtom(dpy, "XdndEnter", False);
	a_position = XInternAtom(dpy, "XdndPosition", False);
	a_status = XInternAtom(dpy, "XdndStatus", False);
	a_leave = XInternAtom(dpy, "XdndLeave", False);
	a_drop = XInternAtom(dpy, "XdndDrop", False);
	a_finished = XInternAtom(dpy, "XdndFinished", False);
	a_selection = XInternAtom(dpy, "XdndSelection", False);
	a_typelist = XInternAtom(dpy, "XdndTypeList", False);
	a_copy = XInternAtom(dpy, "XdndActionCopy", False);
	a_move = XInternAtom(dpy, "XdndActionMove", False);
	a_link = XInternAtom(dpy, "XdndActionLink", False);
	a_uri = XInternAtom(dpy, "text/uri-list", False);
	a_targets = XInternAtom(dpy, "TARGETS", False);
	a_timestamp = XInternAtom(dpy, "TIMESTAMP", False);
	a_multiple = XInternAtom(dpy, "MULTIPLE", False);
	a_integer = XA_INTEGER;
	(void)a_typelist;
	(void)a_multiple;
	action_atom = !strcmp(action, "move") ? a_move : !strcmp(action, "link") ? a_link : a_copy;

	win = XCreateSimpleWindow(dpy, DefaultRootWindow(dpy), -10, -10, 1, 1, 0, 0, 0);
	XSelectInput(dpy, win, PropertyChangeMask);
	long ver = 5;
	XChangeProperty(dpy, win, a_aware, XA_ATOM, 32, PropModeReplace, (unsigned char *)&ver, 1);
	own_time = server_time();
	XSetSelectionOwner(dpy, a_selection, win, own_time);
	if (XGetSelectionOwner(dpy, a_selection) != win)
	{
		logf_("could not take XdndSelection");
		return 1;
	}
	logf_("source window 0x%lx owns XdndSelection (time %lu), mode=%s action=%s, offers %zu bytes of text/uri-list", win, own_time, mode, action, body_len);

	Window target = find_target(DefaultRootWindow(dpy), x, y);
	if (target == None)
	{
		logf_("no XdndAware window at %d,%d", x, y);
		return 3;
	}
	logf_("target window 0x%lx", target);

	long data[5];
	int accepted = 0;
	send_client(target, a_enter, (long)win, (5L << 24), (long)a_uri, 0, 0);
	logf_("send XdndEnter version=5 type=text/uri-list");
	// Two positions 600 ms apart (Uno answers the first one before a drop target has seen a move)
	for (int step = 0; step < 2; step++)
	{
		int px = x - (step == 0 ? 2 : 0), py = y - (step == 0 ? 1 : 0);
		send_client(target, a_position, (long)win, 0, ((long)px << 16) | (long)py, (long)own_time, (long)action_atom);
		logf_("send XdndPosition %d,%d action=%s", px, py, name(action_atom));
		if (wait_for(a_status, 3000, data))
			accepted = (int)(data[1] & 1);
		else
			logf_("no XdndStatus within 3000 ms");
		pump(600);
	}

	if (!accepted && !force_drop)
	{
		logf_("target did not accept: send XdndLeave");
		send_client(target, a_leave, (long)win, 0, 0, 0, 0);
		XSetSelectionOwner(dpy, a_selection, None, own_time);
		XFlush(dpy);
		return 2;
	}

	send_client(target, a_drop, (long)win, 0, (long)own_time, 0, 0);
	logf_("send XdndDrop time=%lu", own_time);
	int finished = wait_for(a_finished, 5000, data);
	int ok = finished && (data[1] & 1);
	if (!finished)
		logf_("no XdndFinished within 5000 ms");

	if (strcmp(mode, "keep") == 0)
	{
		logf_("mode keep: still the owner of XdndSelection for %d ms", hold_ms);
		pump(hold_ms);
	}
	XSetSelectionOwner(dpy, a_selection, None, own_time);
	XFlush(dpy);
	logf_("released XdndSelection");
	pump(300);
	logf_("result: finished=%d accepted=%d served=%d requests_not_answered=%d", finished, ok, served, silent_skipped);
	return ok ? 0 : 2;
}
