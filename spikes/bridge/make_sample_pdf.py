"""Write a small text-only PDF with N pages of generated, public-domain sentences."""
import sys

SENTENCES = [
    "A battery supplies energy to a small lamp.",
    "When the switch is closed, the lamp emits light.",
    "Opening the switch turns the lamp off.",
    "Energy is conserved in every closed system.",
    "The resistance of a wire grows with its length.",
    "Current flows from higher to lower potential.",
]


def build(pages):
    objects = ["<< /Type /Catalog /Pages 2 0 R >>", None,
               "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]
    kids = []
    for p in range(pages):
        lines = ["Chapter %d, page %d" % (p // 10 + 1, p + 1)]
        lines += [SENTENCES[(p + i) % len(SENTENCES)] for i in range(12)]
        stream = "BT /F1 12 Tf 70 740 Td 20 TL " + " T* ".join("(" + s + ") Tj" for s in lines) + " ET"
        objects.append("<< /Length %d >>\nstream\n%s\nendstream" % (len(stream), stream))
        content_no = len(objects)
        objects.append("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
                       "/Resources << /Font << /F1 3 0 R >> >> /Contents %d 0 R >>" % content_no)
        kids.append("%d 0 R" % len(objects))
    objects[1] = "<< /Type /Pages /Count %d /Kids [%s] >>" % (pages, " ".join(kids))
    out = bytearray(b"%PDF-1.4\n")
    offsets = []
    for number, obj in enumerate(objects, 1):
        offsets.append(len(out))
        out += ("%d 0 obj\n%s\nendobj\n" % (number, obj)).encode("latin-1")
    xref = len(out)
    out += ("xref\n0 %d\n0000000000 65535 f \n" % (len(objects) + 1)).encode()
    for off in offsets:
        out += ("%010d 00000 n \n" % off).encode()
    out += ("trailer\n<< /Size %d /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n" % (len(objects) + 1, xref)).encode()
    return bytes(out)


if __name__ == "__main__":
    with open(sys.argv[1], "wb") as f:
        f.write(build(int(sys.argv[2])))
