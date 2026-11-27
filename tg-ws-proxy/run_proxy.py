import os
import sys

if __name__ == '__main__':
    root = os.path.dirname(os.path.abspath(__file__))
    if root not in sys.path:
        sys.path.insert(0, root)
    from proxy.tg_ws_proxy import main
    sys.exit(main() or 0)
