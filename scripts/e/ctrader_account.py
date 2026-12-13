"""The account rule of every cTrader run, the same as AccountGuard in clients/dotnet-e/tests/Pantomima.Client.CTrader:
the active account is a demo account and it is the one the stand is pinned to (PANTOMIMA_CTRADER_ACCOUNT).
Fails closed: an unreadable type or number, or copies of the selector that disagree, are a refusal."""
import os
import re

TYPE_ID = "CTraderAccountTypeTextBlock_AId"
NUMBER_ID = "CTraderAccountNumberTextBlock_AId"
PIN = "PANTOMIMA_CTRADER_ACCOUNT"
DEMO = "Demo"
# Controls that change the active account: the selector opens the list of every account of the login, Live included.
ACCOUNT_CONTROLS = {"CTraderAccountSelectorButton_AId", TYPE_ID, NUMBER_ID, "CTraderAccountDetailsTextBlock_AId",
                    "AccountType_AId"}


def type_of(text):
    t = (text or "").split("•")[0].strip()
    return t or None


def label_of(text):
    """The account label (its nickname, else its number) before the bullet, with every kind of space dropped."""
    label = re.sub(r"\s", "", (text or "").split("•")[0])
    return label or None


def mask(number):
    return "…" + number[-3:] if number and len(number) > 3 else (number or "?")


def read(names_by_id):
    """names_by_id(test_id) -> every name of the nodes with that id. Returns (type, number), None when unreadable."""
    types = {type_of(n) for n in names_by_id(TYPE_ID)}
    numbers = {label_of(n) for n in names_by_id(NUMBER_ID)}
    return (next(iter(types)) if len(types) == 1 else None, next(iter(numbers)) if len(numbers) == 1 else None)


def refusal(seen, pin):
    """None when it is safe to act; otherwise why not."""
    kind, number = seen
    if kind is None:
        return "the account type in the top-right selector is unreadable or its copies disagree"
    if kind != DEMO:
        return f"the active account is '{kind}', not {DEMO}"
    want = label_of(pin)
    if want is None:
        return f"{PIN} is not set: pin the demo account of this stand (the active one is {kind} {mask(number)})"
    if number is None:
        return "the account number in the top-right selector is unreadable or its copies disagree"
    if number != want:
        return f"the active demo account is {mask(number)}, the stand is pinned to {mask(want)}"
    return None


def pin_from_environment():
    return (os.environ.get(PIN) or "").strip() or None
