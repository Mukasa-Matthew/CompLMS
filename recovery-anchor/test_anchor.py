import concurrent.futures
import http.client
import json
import os
import tempfile
import threading
import unittest
import uuid

import anchor


class AnchorTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.tmp.name, "anchor.sqlite")
        self.installation = str(uuid.uuid4())
        anchor.initialize(self.path, self.installation)
        self.initial = {"installation": self.installation, "epoch": 0, "sequence": 0, "generation": str(uuid.UUID(int=0)), "revoked": [], "keyHash": anchor.hashlib.sha256(b'').hexdigest().upper()}

    def tearDown(self):
        self.tmp.cleanup()

    def test_monotonic_persistent_idempotent_and_no_reinitialize(self):
        next_state = {**self.initial, "epoch": 1, "sequence": 1, "generation": str(uuid.uuid4())}
        self.assertEqual(next_state, anchor.update(self.path, self.initial, next_state))
        self.assertEqual(next_state, anchor.update(self.path, self.initial, next_state))
        self.assertIsNone(anchor.update(self.path, self.initial, {**next_state, "epoch": 2}))
        with anchor.connect(self.path) as db:
            self.assertEqual(next_state, anchor.read(db))
        with self.assertRaises(FileExistsError):
            anchor.initialize(self.path, self.installation)
        with self.assertRaises(ValueError):
            anchor.update(self.path, next_state, self.initial)

    def test_concurrent_updates_only_one_wins(self):
        choices = [{**self.initial, "epoch": 1, "generation": str(uuid.uuid4())} for _ in range(8)]
        with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
            results = list(pool.map(lambda state: anchor.update(self.path, self.initial, state), choices))
        self.assertEqual(1, sum(result is not None for result in results))

    def test_malformed_and_overflow(self):
        for bad in [-1, True, 2**63, "1"]:
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                anchor.update(self.path, self.initial, {**self.initial, "epoch": bad})
        with self.assertRaises(ValueError):
            anchor.update(self.path, self.initial, {**self.initial, "generation": str(uuid.uuid4())})
        with self.assertRaises(ValueError):
            anchor.no_duplicates([("epoch", 1), ("epoch", 2)])

    def test_revocations_are_durable_and_cannot_be_removed(self):
        key = "A" * 64
        next_state = {**self.initial, "sequence": 1, "revoked": [key]}
        self.assertEqual(next_state, anchor.update(self.path, self.initial, next_state))
        with anchor.connect(self.path) as db:
            self.assertEqual([key], anchor.read(db)["revoked"])
        with self.assertRaises(ValueError):
            anchor.update(self.path, next_state, {**next_state, "sequence": 2, "revoked": []})
        with self.assertRaises(ValueError):
            anchor.update(self.path, next_state, {**next_state, "revoked": [key, "B" * 64]})
        with self.assertRaises(ValueError):
            anchor.update(self.path, next_state, {**next_state, "keyHash": "B" * 64})

    def test_missing_state_is_not_recreated(self):
        os.rename(self.path, self.path + ".old")
        with self.assertRaises(Exception):
            anchor.update(self.path, self.initial, self.initial)
        self.assertFalse(os.path.exists(self.path))

    def test_corrupt_state_is_not_silently_reset(self):
        with open(self.path, "wb") as stream:
            stream.write(b"corrupted anchor state")
        with self.assertRaises(anchor.sqlite3.DatabaseError):
            anchor.update(self.path, self.initial, self.initial)
        with open(self.path, "rb") as stream:
            self.assertEqual(b"corrupted anchor state", stream.read())

    def test_http_requires_auth_and_rejects_duplicate_json(self):
        server = anchor.ThreadingHTTPServer(("127.0.0.1", 0), anchor.Handler)
        server.state_path, server.token = self.path, "x" * 43
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            client = http.client.HTTPConnection("127.0.0.1", server.server_port, timeout=2)
            client.request("GET", "/v1/anchor")
            response = client.getresponse()
            self.assertEqual(401, response.status)
            response.read()
            client.request("GET", "/v1/anchor", headers={"Authorization": "Bearer " + server.token})
            response = client.getresponse()
            self.assertEqual(200, response.status)
            self.assertEqual(self.initial, json.loads(response.read()))
            client.request("POST", "/v1/anchor/compare-and-set", body='{"expected":{},"expected":{},"desired":{}}',
                           headers={"Authorization": "Bearer " + server.token})
            response = client.getresponse()
            self.assertEqual(400, response.status)
            response.read()
            client.close()
        finally:
            server.shutdown()
            thread.join()
            server.server_close()


if __name__ == "__main__":
    unittest.main()
