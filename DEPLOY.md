# Deploy on Oracle Cloud's free ARM server

The whole system runs on one **Always Free** Oracle Cloud VM (Ampere A1, 1 core, 6 GB),
with HTTPS on the bank's sign-in page. It costs nothing while you stay within the free
limits. CI runs the same stack on an ARM machine on every pull request.

> This is a demo. The passwords and secrets in `docker-compose.yml` and `deploy/` are
> public, throwaway values. Don't put real customers or real phone numbers in it.

## 1. Before you start

- **Your card:** Oracle checks it with a temporary hold, then releases it. It accepts
  credit cards and debit cards that work like credit cards, not prepaid or virtual ones.
  If your bank blocks international online payments by default, turn them on first.
- **Account:** sign up at [oracle.com/cloud/free](https://www.oracle.com/cloud/free/).
- **Home region:** pick it carefully. Free servers can only live there, and it can't be
  changed later. Choose one near you and the people who will try the demo.

## 2. Create the server

In the Oracle Cloud console, open **Compute → Instances → Create instance**:

1. **Image and shape:** shape **Ampere → VM.Standard.A1.Flex** with **1 OCPU** and
   **6 GB** of memory, and image **Canonical Ubuntu 24.04** (the ARM build). The stack
   uses about 1.7 GB; on a 12 GB server that is under the 20% that Oracle treats as idle
   (see the end of this page), on 6 GB it is not.
2. **Networking:** create a new virtual cloud network with a public subnet, and assign a
   public IPv4 address.
3. **SSH keys:** upload your public key, or download the key pair it generates.
4. Create it, and note its **public IP address**.

If it says the shape is out of capacity, try another availability domain, or try again
later.

## 3. Open ports 80 and 443

1. Open the instance's subnet, then its **Default security list**, and **Add ingress
   rules**: source `0.0.0.0/0`, protocol TCP, destination port `80`. Add another for `443`.
   Open nothing else: Kafka, Postgres and Keycloak (admin / admin) must stay private.
2. Ubuntu on Oracle Cloud also has its own firewall that only lets SSH in. Connect and
   allow the two ports there too:

```bash
ssh ubuntu@<public-ip>
sudo iptables -I INPUT -p tcp -m multiport --dports 80,443 -j ACCEPT
sudo netfilter-persistent save
```

## 4. Install Docker

```bash
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker ubuntu
exit   # log out and back in, so the group change applies
```

## 5. Start it

The server gets a free name from [sslip.io](https://sslip.io): your IP with dashes, for
example `203-0-113-7.sslip.io` for `203.0.113.7`. Caddy gets an HTTPS certificate for it.

```bash
ssh ubuntu@<public-ip>
git clone https://github.com/SuperMo0/sim-swap-fraud-check.git
cd sim-swap-fraud-check
echo "SITE_ADDRESS=203-0-113-7.sslip.io" > .env   # your IP, with dashes
docker compose -f docker-compose.yml -f deploy/oracle/compose.https.yml up -d --build
```

The first start builds the three services and takes several minutes. Then open
`https://203-0-113-7.sslip.io` (your name) and sign in with the demo accounts in the
[README](README.md#try-it).

## 6. After a reboot

Nothing to do. Docker starts with the server, and every container restarts by itself.
To check: `sudo reboot`, wait a minute, and open the page again.

## Keep it up to date

```bash
cd sim-swap-fraud-check
git pull
docker compose -f docker-compose.yml -f deploy/oracle/compose.https.yml up -d --build
```

## See traces and logs

The Aspire dashboard isn't public. Open it through SSH from your own computer:

```bash
ssh -L 18888:localhost:18888 ubuntu@<public-ip>
```

then go to http://localhost:18888.

## Good to know

- **Idle servers:** Oracle can reclaim a free server whose CPU, network and memory use all
  stay under 20% for 7 days. The stack's 1.7 GB is about 28% of 6 GB, which keeps the
  server above that line.
- **Free limits:** 2 OCPUs and 12 GB of A1 for the whole account, and 200 GB of disk.
  This server uses half of the A1 allowance.
