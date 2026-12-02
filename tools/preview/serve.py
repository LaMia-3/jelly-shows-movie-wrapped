"""Serve the assembled preview with the content types the plugin's controller would use.

python -m http.server guesses MIME from the file extension, and the plugin's assets are served from
extensionless routes (.../Client/Script and .../Client/Styles). Chrome refuses a stylesheet whose
type is not text/css, so a stock static server would silently drop the plugin's styling and the
preview would look wrong in a way the plugin is not responsible for.
"""

import functools
import http.server
import os
import socketserver
import sys

TYPES = {
    "Styles": "text/css; charset=utf-8",
    "Script": "text/javascript; charset=utf-8",
}


class Handler(http.server.SimpleHTTPRequestHandler):
    def guess_type(self, path):
        name = os.path.basename(path)
        if name in TYPES:
            return TYPES[name]
        return super().guess_type(path)

    def log_message(self, fmt, *args):
        sys.stderr.write("%s - %s\n" % (self.address_string(), fmt % args))


def main():
    root = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
    port = int(sys.argv[2]) if len(sys.argv) > 2 else 8090
    os.chdir(root)
    with socketserver.ThreadingTCPServer(("0.0.0.0", port), functools.partial(Handler, directory=root)) as httpd:
        print("serving %s on %d" % (root, port), flush=True)
        httpd.serve_forever()


if __name__ == "__main__":
    main()
