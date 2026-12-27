# Deploy on a small cloud server

The whole system runs on one small ARM server, with HTTPS on the bank's sign-in page.
Two setups are written out and tested:

| | Server | Memory | Cost |
| --- | --- | --- | --- |
| [AWS](#aws-t4gsmall-2-gb) | EC2 t4g.small | 2 GB, plus a swap file | Paid from the free plan's credits for up to 6 months, then about $18 a month |
| [Oracle Cloud](#oracle-cloud-always-free-6-gb) | Ampere A1, 1 core | 6 GB | Free while you stay within the Always Free limits |

**These servers run the last Postgres version, commit `5733bb0`, not the newest `main`.**
Since then the project uses SQL Server, which can't run on either server: Microsoft has no
ARM image for it, and it needs 2 GB of memory for itself. The steps below check that commit
out. Run this once on a server that already runs `main`, so that a later `git pull` can't
move it to SQL Server:

```bash
cd sim-swap-fraud-check
git fetch origin
git checkout 5733bb0
```

If that moved the server to a newer commit, build and start it again as in
[Keep it up to date](#keep-it-up-to-date).

CI runs that commit on an ARM machine on every pull request, with the 2 GB settings and
its containers held to 1650 MiB with no swap, which is what a 2 GB server leaves free.

> This is a demo. The passwords and secrets in `docker-compose.yml` and `deploy/` are
> public, throwaway values. Don't put real customers or real phone numbers in it.

Both setups need a card that works for international online payments. If your bank
blocks those by default, turn them on before you sign up.

## AWS: t4g.small, 2 GB

### 1. Create the account

1. Sign up at [aws.amazon.com/free](https://aws.amazon.com/free/) and choose the
   **Free plan**. It comes with $100 in credits, and up to $100 more for trying some
   services. It never charges your card: it ends after **6 months or when the credits run
   out**, whichever comes first. Then the account closes unless you upgrade it to the paid
   plan, and AWS keeps your data for 90 days.
2. **Budget alert:** open **Billing and Cost Management → Budgets → Create budget**,
   choose **Use a template → Monthly cost budget**, set the amount to `100.00` and enter
   your email. This is one of the steps that earns $20 of the extra credits. AWS also
   emails you when 50%, 25% and 10% of your credits are left.
3. **Credits left and the end date:** the **Cost and Usage** widget on the Console Home
   page shows the credits left and the days left on the plan. The **Credits** page in
   Billing and Cost Management lists each credit.

### 2. Create the server

Pick the region near you and the people who will try the demo (top right of the
console). Then open **EC2 → Instances → Launch instances**:

1. **Image:** **Ubuntu Server 24.04 LTS**, architecture **64-bit (Arm)**.
2. **Instance type:** **t4g.small** (2 vCPUs, 2 GB). On the free plan only small types
   are offered, and this is one of them.
3. **Key pair:** create one and keep the `.pem` file it downloads.
4. **Network settings → Edit:** allow SSH from **My IP**, and allow HTTP and HTTPS from
   anywhere. Open nothing else: Kafka, Postgres and Keycloak (admin / admin) must stay
   private.
5. **Storage:** 20 GiB of **gp3**.
6. Launch it.

Then give it an address that stays the same when the server stops and starts: **EC2 →
Elastic IPs → Allocate Elastic IP address**, then **Actions → Associate Elastic IP
address** and pick the server. Note the address.

Costs in us-east-1, all paid from the credits: the server about $12 a month, the disk
about $1.60 and the public address about $3.60. Other regions cost a little more. A
stopped server still pays for its disk and address.

### 3. Add a swap file

2 GB is enough for the running stack, not for building it. A swap file covers the build:

```bash
chmod 400 my-key.pem
ssh -i my-key.pem ubuntu@<elastic-ip>
sudo fallocate -l 2G /swapfile
sudo chmod 600 /swapfile
sudo mkswap /swapfile
sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab
echo 'vm.swappiness=10' | sudo tee /etc/sysctl.d/99-swappiness.conf
sudo sysctl -p /etc/sysctl.d/99-swappiness.conf
```

The low swappiness keeps the running services in memory and leaves the swap file for the
build and start-up peaks. A service the kernel moved to swap answers its next request
slowly.

Ubuntu on AWS has no firewall of its own turned on, so the security group from step 2 is
the only one.

### 4. Install Docker and start it

Follow [Install Docker and start it](#install-docker-and-start-it) below. In the `.env`
file, include the small-server settings in `COMPOSE_FILE`.

## Oracle Cloud: Always Free, 6 GB

### 1. Create the account

- **Your card:** Oracle checks it with a temporary hold, then releases it. It accepts
  credit cards and debit cards that work like credit cards, not prepaid or virtual ones.
- **Account:** sign up at [oracle.com/cloud/free](https://www.oracle.com/cloud/free/).
- **Home region:** pick it carefully. Free servers can only live there, and it can't be
  changed later.

### 2. Create the server

In the Oracle Cloud console, open **Compute → Instances → Create instance**:

1. **Image and shape:** shape **Ampere → VM.Standard.A1.Flex** with **1 OCPU** and
   **6 GB** of memory, and image **Canonical Ubuntu 24.04** (the ARM build).
2. **Networking:** create a new virtual cloud network with a public subnet, and assign a
   public IPv4 address.
3. **SSH keys:** upload your public key, or download the key pair it generates.
4. Create it, and note its **public IP address**.

If it says the shape is out of capacity, try another availability domain, or try again
later.

### 3. Open ports 80 and 443

1. Open the instance's subnet, then its **Default security list**, and **Add ingress
   rules**: source `0.0.0.0/0`, protocol TCP, destination port `80`. Add another for `443`.
   Open nothing else.
2. Ubuntu on Oracle Cloud also has its own firewall that only lets SSH in. Connect and
   allow the two ports there too:

```bash
ssh ubuntu@<public-ip>
sudo iptables -I INPUT -p tcp -m multiport --dports 80,443 -j ACCEPT
sudo netfilter-persistent save
```

### 4. Install Docker and start it

Follow the next section. 6 GB needs no small-server settings.

### Good to know

- **Idle servers:** Oracle can reclaim a free server whose CPU, network and memory use all
  stay under 20% for 7 days. The stack's 1.7 GB is about 28% of 6 GB, which keeps the
  server above that line.
- **Free limits:** 2 OCPUs and 12 GB of A1 for the whole account, and 200 GB of disk.
  This server uses half of the A1 allowance.

## Install Docker and start it

```bash
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker ubuntu
exit   # log out and back in, so the group change applies
```

The server gets a free name from [sslip.io](https://sslip.io): your IP with dashes, for
example `203-0-113-7.sslip.io` for `203.0.113.7`. Caddy gets an HTTPS certificate for it.
The `.env` file tells Docker Compose the name and which files to use, so every later
command is a plain `docker compose`.

```bash
git clone https://github.com/SuperMo0/sim-swap-fraud-check.git
cd sim-swap-fraud-check
git checkout 5733bb0   # the last version on Postgres
cat > .env <<'EOF'
SITE_ADDRESS=203-0-113-7.sslip.io
COMPOSE_FILE=docker-compose.yml:deploy/https/compose.https.yml
EOF
```

Put your own IP, with dashes, in `SITE_ADDRESS`. On a 2 GB server, add the small-server
settings:

```bash
COMPOSE_FILE=docker-compose.yml:deploy/small/compose.small.yml:deploy/https/compose.https.yml
```

Build the three services one at a time, so the build fits in the memory, then start:

```bash
for service in simswap-api sim-events-producer fraud-guard; do docker compose build "$service"; done
docker compose up -d
```

The first build takes several minutes, longer on 2 GB. Then open
`https://203-0-113-7.sslip.io` (your name) and sign in with the demo accounts in the
[README](README.md#try-it).

### After a reboot

Nothing to do. Docker starts with the server, and every container restarts by itself.
To check: `sudo reboot`, wait a minute, and open the page again.

### Keep it up to date

The code stays on that commit. Build again now and then, to get security fixes in the .NET
base images:

```bash
cd sim-swap-fraud-check
for service in simswap-api sim-events-producer fraud-guard; do docker compose build --pull "$service"; done
docker compose up -d
```

### See traces and logs

The Aspire dashboard isn't public. Open it through SSH from your own computer (add
`-i my-key.pem` on AWS):

```bash
ssh -L 18888:localhost:18888 ubuntu@<public-ip>
```

then go to http://localhost:18888.
