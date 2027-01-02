"""更新の情報（ファイル名.json）に署名する。ECDSA P-256、署名は r||s を base64。

  sign.py keygen <秘密の鍵の保存先.pem>   試験用の鍵を作り、公開鍵（SPKI の base64）を表示する
  sign.py manifest <版> <ファイル>        <ファイル>.json を作る。鍵は環境変数 UPDATE_SIGNING_KEY（PEM の中身）
                                          または UPDATE_SIGNING_KEY_FILE（PEM のパス）

署名の対象は "ScanHunter\\n<ファイル名>\\n<版>\\n<SHA-256 の小文字>"。アプリ側（Updater.cs）と同じ。
"""
import base64, hashlib, json, os, pathlib, re, sys

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.asymmetric.utils import decode_dss_signature


def load_key():
    pem = os.environ.get("UPDATE_SIGNING_KEY", "").strip()
    path = os.environ.get("UPDATE_SIGNING_KEY_FILE", "")
    if not pem and path:
        pem = pathlib.Path(path).read_text()
    if not pem:
        sys.exit("署名の鍵がありません（GitHub の Secrets に UPDATE_SIGNING_KEY を入れてください）")
    key = serialization.load_pem_private_key(pem.encode(), password=None)
    assert isinstance(key, ec.EllipticCurvePrivateKey) and key.curve.name == "secp256r1", "P-256 の鍵ではありません"
    return key


def public_b64(key) -> str:
    der = key.public_key().public_bytes(serialization.Encoding.DER, serialization.PublicFormat.SubjectPublicKeyInfo)
    return base64.b64encode(der).decode()


def manifest(key, version: str, name: str, sha256: str) -> dict:
    assert re.fullmatch(r"\d{1,6}(\.\d{1,6}){0,3}", version), f"版の書き方が違います: {version}"
    message = f"ScanHunter\n{name}\n{version}\n{sha256.lower()}".encode()
    r, s = decode_dss_signature(key.sign(message, ec.ECDSA(hashes.SHA256())))
    sig = base64.b64encode(r.to_bytes(32, "big") + s.to_bytes(32, "big")).decode()
    return {"version": version, "sha256": sha256.lower(), "sig": sig}


def main():
    if sys.argv[1:2] == ["keygen"]:
        key = ec.generate_private_key(ec.SECP256R1())
        pathlib.Path(sys.argv[2]).write_bytes(key.private_bytes(
            serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
        print(public_b64(key))
    elif sys.argv[1:2] == ["manifest"]:
        version, file = sys.argv[2], pathlib.Path(sys.argv[3])
        key = load_key()
        # アプリに入れた公開鍵（EXPECT_PUBLIC_KEY）と対でなければ、配っても更新できないので止める
        expect = os.environ.get("EXPECT_PUBLIC_KEY", "")
        if expect != public_b64(key):
            sys.exit("署名の鍵が、アプリに入れた公開鍵と対になっていません")
        sha = hashlib.sha256(file.read_bytes()).hexdigest()
        file.with_name(file.name + ".json").write_text(json.dumps(manifest(key, version, file.name, sha)) + "\n")
        print(f"{file.name}.json に署名しました（公開鍵 {public_b64(key)}）")
    else:
        sys.exit(__doc__)


if __name__ == "__main__":
    main()
