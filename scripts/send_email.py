import json
import os
import smtplib
import ssl
import sys
from email.message import EmailMessage
from html import escape


def required(name: str) -> str:
    value = os.environ.get(name, "").strip()
    if not value:
        raise RuntimeError(f"Email delivery is not configured: {name} is missing.")
    return value


def send(payload: dict[str, str]) -> None:
    host = required("CAMPUSSYNC_SMTP_HOST")
    username = required("CAMPUSSYNC_SMTP_USERNAME")
    password = required("CAMPUSSYNC_SMTP_PASSWORD")
    if host.lower() == "smtp.gmail.com":
        password = "".join(password.split())
    sender = os.environ.get("CAMPUSSYNC_SMTP_FROM", username).strip()
    port = int(os.environ.get("CAMPUSSYNC_SMTP_PORT", "587"))

    recipient = payload["to"]
    code = payload["code"]
    message = EmailMessage()
    purpose = payload.get("purpose", "signup")
    if purpose == "password-reset":
        message["Subject"] = "Your CampusSync password reset code"
        intro = "password reset"
    else:
        message["Subject"] = "Your CampusSync verification code"
        intro = "verification"
    message["From"] = sender
    message["To"] = recipient
    message.set_content(
        f"Your CampusSync {intro} code is {code}. "
        "It expires in 10 minutes. If you did not request it, ignore this email."
    )
    message.add_alternative(
        f"<p>Your CampusSync {intro} code is "
        f"<strong>{escape(code)}</strong>.</p>"
        "<p>It expires in 10 minutes. If you did not request it, ignore this email.</p>",
        subtype="html",
    )

    context = ssl.create_default_context()
    if port == 465:
        with smtplib.SMTP_SSL(host, port, context=context, timeout=20) as client:
            client.login(username, password)
            client.send_message(message)
    else:
        with smtplib.SMTP(host, port, timeout=20) as client:
            client.ehlo()
            client.starttls(context=context)
            client.ehlo()
            client.login(username, password)
            client.send_message(message)


def main() -> int:
    try:
        payload = json.load(sys.stdin)
        if set(payload) not in ({"to", "code"}, {"to", "code", "purpose"}):
            raise ValueError("Expected email payload with to, code, and optional purpose fields.")
        send(payload)
        return 0
    except Exception as error:
        print(str(error), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
