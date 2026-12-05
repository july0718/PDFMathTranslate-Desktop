"""Exercise an isolated PDFMathTranslate WebUI server with a generated public-domain sample PDF.

Verifies both Korean-only (mono) and bilingual (dual) PDF generation and HTTP download,
as well as Hangul text extraction when PyMuPDF is available in the runtime environment.
"""
import argparse
import hashlib
import json
import re
import subprocess
import sys
import tempfile
import time
import uuid
from pathlib import Path
from urllib.parse import quote, urlsplit
from urllib.request import ProxyHandler, Request, build_opener


def sample_pdf():
    lines = [
        "A simple circuit",
        "A battery supplies energy to a small lamp.",
        "When the switch is closed, the lamp emits light.",
        "Opening the switch turns the lamp off.",
    ]
    stream = "BT /F1 14 Tf 70 720 Td 24 TL " + " T* ".join(
        "(" + line + ") Tj" for line in lines
    ) + " ET"
    objects = [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        "<< /Length " + str(len(stream)) + " >>\nstream\n" + stream + "\nendstream",
    ]
    out = bytearray(b"%PDF-1.4\n")
    offsets = []
    for number, obj in enumerate(objects, 1):
        offsets.append(len(out))
        out.extend(f"{number} 0 obj\n{obj}\nendobj\n".encode("ascii"))
    pointer = len(out)
    out.extend(b"xref\n0 6\n0000000000 65535 f \n")
    for offset in offsets:
        out.extend(f"{offset:010d} 00000 n \n".encode("ascii"))
    out.extend(f"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{pointer}\n%%EOF\n".encode("ascii"))
    return bytes(out)


class SmokeTest:
    def __init__(self, args):
        self.args = args
        self.origin = f"http://127.0.0.1:{args.port}"
        self.http = build_opener(ProxyHandler({}))
        self.base = self.origin + "/gradio_api"

    def request(self, url, body=None, content_type=None, timeout=40):
        headers = {"Content-Type": content_type} if content_type else {}
        return self.http.open(Request(url, data=body, headers=headers), timeout=timeout)

    def call(self, name, values):
        url = self.base + "/call/" + name
        with self.request(url, json.dumps({"data": values}).encode(), "application/json") as response:
            event_id = json.load(response)["event_id"]
        with self.request(url + "/" + event_id, timeout=90) as response:
            event = None
            deadline = time.monotonic() + 420
            for line in response:
                if time.monotonic() > deadline:
                    raise TimeoutError("Translation time exceeded")
                line = line.decode("utf-8").rstrip()
                if line.startswith("event: "):
                    event = line[7:]
                elif line.startswith("data: ") and event == "complete":
                    return json.loads(line[6:])
                elif line.startswith("data: ") and event == "error":
                    raise RuntimeError("Job failed. Consult the isolated server log.")
        raise RuntimeError("Server ended the event stream without a result.")

    def check_owner(self):
        proc = subprocess.run(["netstat", "-ano", "-p", "tcp"], capture_output=True, check=True)
        rows = [line.split() for line in proc.stdout.decode("ascii", "ignore").splitlines()]
        owned = any(len(row) == 5 and row[0] == "TCP" and row[1] in (
            f"0.0.0.0:{self.args.port}", f"127.0.0.1:{self.args.port}"
        ) and row[2] == "0.0.0.0:0" and row[4] == str(self.args.pid) for row in rows)
        if not owned:
            raise RuntimeError("Specified port does not belong to the designated test process.")

    def download_and_verify(self, entry, label, out_dir):
        if not isinstance(entry, dict) or not entry.get("path"):
            raise RuntimeError(f"WebUI job did not return a {label} PDF.")
        url = entry.get("url") or self.base + "/file=" + quote(entry["path"].replace("\\", "/"), safe="/:")
        parsed = urlsplit(url)
        if parsed.hostname not in ("127.0.0.1", "localhost") or parsed.port != self.args.port or parsed.scheme != "http":
            raise ValueError(f"Unexpected WebUI download URL for {label}.")
        with self.request(url) as response:
            data = response.read()
        assert data.startswith(b"%PDF-") and b"%%EOF" in data[-512:], f"Invalid PDF header/footer for {label}"
        destination = out_dir / f"downloaded-{label}-{uuid.uuid4().hex[:8]}.pdf"
        destination.write_bytes(data)
        print(f"Downloaded {label} PDF: {destination.name}, {len(data)} bytes, sha256={hashlib.sha256(data).hexdigest()}")
        packages = Path(sys.executable).resolve().parents[1] / "site-packages"
        if packages.is_dir():
            if str(packages) not in sys.path:
                sys.path.insert(0, str(packages))
            import pymupdf
            with pymupdf.open(destination) as doc:
                full_text = " ".join(page.get_text() for page in doc)
                has_hangul = bool(re.search("[가-힣]", full_text))
                print(f"  {label}: Pages={len(doc)}, Hangul={has_hangul}, English={'lamp' in full_text.lower()}")
                if not has_hangul:
                    raise ValueError(f"{label} PDF downloaded but no Korean text was extractable.")

    def run(self):
        self.check_owner()
        with self.request(self.origin + "/config") as response:
            config = json.load(response)
        assert config["title"] == "PDFMathTranslate - PDF Translation with preserved formats"
        components = {c["id"]: c for c in config["components"]}
        dep = next(d for d in config["dependencies"] if d["api_name"] == "translate_files")
        inputs = [components[i] for i in dep["inputs"]]
        assert [c["type"] for c in inputs[:6]] == [
            "radio", "file", "textbox", "dropdown", "dropdown", "dropdown"
        ]
        values = [c["props"].get("value") for c in inputs]
        values[:10] = ["File", None, "", "SiliconFlowFree", "English", "Korean", "All", "", True, False]
        if not self.args.submit:
            print("Checked endpoint and input component types. No translation submitted.")
            return
        self.check_owner()
        filename = "sample-circuit.pdf"
        payload = sample_pdf()
        boundary = uuid.uuid4().hex
        body = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"files\"; filename=\"{filename}\"\r\n"
                "Content-Type: application/pdf\r\n\r\n").encode() + payload + f"\r\n--{boundary}--\r\n".encode()
        with self.request(self.base + "/upload", body, "multipart/form-data; boundary=" + boundary) as response:
            uploaded = json.load(response)[0]
        values[1] = [{"path": uploaded, "orig_name": filename, "size": len(payload),
                      "mime_type": "application/pdf", "meta": {"_type": "gradio.FileData"}}]
        print(f"Uploaded {len(payload)} generated PDF bytes. Submitting English to Korean via SiliconFlowFree.", flush=True)
        result = self.call("translate_files", values)
        with tempfile.TemporaryDirectory(prefix="pmt-smoke-out-") as tmp:
            out_dir = Path(tmp)
            # result[1] is mono PDF, result[2] is dual PDF in pdf2zh-next Gradio WebUI
            self.download_and_verify(result[1], "mono", out_dir)
            self.download_and_verify(result[2], "dual", out_dir)
        print("PASS: Both Korean-only (mono) and bilingual (dual) PDFs verified.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", type=int, required=True)
    parser.add_argument("--pid", type=int, required=True, help="PID of the isolated test server's listener")
    parser.add_argument("--submit", action="store_true", help="Send the generated sample to the test translator")
    SmokeTest(parser.parse_args()).run()
