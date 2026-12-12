# Mobile app reachability, push and the HTTPS rule

**For:** the licensee's IT administrator and the hosted-service operator. **Requirement:** MOB-29 (with PLT-04 no outbound
calls, PLT-07 security pack, PLT-19 address ranges). You do not need to read source code.

## 1. How phones reach your server (the default model)

The Wrenchwell technician app talks to **one server: yours**. It is built for one server address, set when the licensee
builds the app, and it sends nothing anywhere else. On the plant network the phone reaches the server like any browser
does. On **mobile data (cellular)** the phone is outside your network, so it needs one of two paths:

- **A public HTTPS address** for the server (the same reverse proxy users already reach, section 1 of
  [README.md](README.md)), with a certificate the phone trusts. This is the default and the simplest.
- **A VPN** the phone joins, so it reaches the internal address through your network.

The app works offline in between: entries are saved on the phone and sent when it can reach the server again.

## 2. HTTPS only in a release build

A release build of the app **refuses a plain http:// server address**. It shows "This build needs an https server
address" when it starts and sends nothing. A development build may use http for a local test server only.

## 3. Address ranges (IP allow-lists) and phones

If you set an address range for a team or a person (Users or Teams, "Address ranges"), **sign-in, session renewal and
badge sign-in from any other address are refused** - phones included. A phone on mobile data has a carrier address that
is not in your range, so it will be refused. The screen warns you ("Phones on mobile data will be refused if this list is
set"). Either give field teams no range, add the VPN's exit address, or have phones use the VPN.

## 4. Push notifications

- Push is **off** until an administrator proposes it and a **second** administrator approves it (Admin, Mobile settings,
  Push settings). Turning it off needs no second person.
- **Installed edition (licensee):** you choose the provider and hold its credential; the credential is stored encrypted
  and is never shown again (it reads "Set"). The phone gets its push token from its own operating system; only if you
  choose the Expo relay does the phone contact Expo's service.
- **Hosted edition only - the CascadingWave-held relay:** a hosted customer may use a relay CascadingWave holds. This is
  a **documented exception** to "no outbound calls": it cannot be turned on until an Administrator acknowledges it, and
  who acknowledged and when is stored and audited. It is listed in the security pack ([egress.md](../security/egress.md)).
- **What a push says (the payload rule):** only "You have a new notification", plus the work order number if you allow it.
  Never a description, site, asset, person, customer or safety detail, and no badge count. The phone shows the detail only
  after it is unlocked, fetched from your server.
- Quiet hours delay a push to the end of the person's quiet time; emergency notices are never delayed.
