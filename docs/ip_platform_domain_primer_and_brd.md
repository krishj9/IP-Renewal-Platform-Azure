# IP & Trademark Management Platform — Domain Primer & Plain-English BRD

> **Note:** This repository is a **non-commercial reference architecture and learning prototype**, not a commercial product or competitor to businesses in the IP management industry. References to "our platform", "customers", and "$500/month" describe a fictional sample domain scenario used solely to model realistic multi-tenant architecture, accounting, and payment-safety invariants with mocked PTOs and mock payment tokens.

This document is written in **plain English with zero technical or cloud jargon**. Its goal is to make the Intellectual Property (IP) management domain completely clear before you look at any software architecture or code.

---

# Part 1: Domain Primer (Plain-English Cheat Sheet)

## Sample Business Domain (Fictional Scenario)
When a company invents a product (a **patent**) or creates a brand name/logo (a **trademark**), the government grants them legal protection—but only if they **keep paying renewal fees on time**. If a company misses a deadline, they can permanently lose a patent worth millions of dollars.

This fictional sample domain models two distinct billing streams:
1. **Software Subscription (Standard Plan):** Companies and law firms pay a flat monthly fee ($500/month) to use our software to track all their patents, trademarks, and upcoming deadlines in one place.
2. **Renewal Payment Service:** Instead of the customer figuring out how to pay 50 different government offices around the world, they click **"Pay"** in our software. We pay the government office on their behalf, verify the receipt, and charge them a **service fee** on top of the government’s official fee.

## Plain-English Glossary

| Term | Plain-English Meaning | Everyday Analogy |
|---|---|---|
| **PTO** | Patent & Trademark Office—the government agency that registers and renews patents/trademarks (e.g., USPTO in the U.S., EPO in Europe). | Like the DMV for inventions and brand names. |
| **Docketing** | Recording legal deadlines and tracking what action is due by when. | A high-stakes calendar where missing a reminder can cost you your legal rights. |
| **Annuity / Maintenance Fee** | The recurring government fee required to keep a patent alive. (In the U.S., it is paid at 3.5, 7.5, and 11.5 years—not literally every year.) | Renewing your car registration so it stays legal to drive. |
| **Grace Period** | An extra window after a missed deadline where you can still pay by adding a late surcharge. After this ends, the patent dies. | A 30-day late-fee window on a bill before your service is permanently shut off. |
| **Local Agent** | A licensed local law firm or representative in a foreign country. Some foreign PTOs legally require a local agent to submit payments. | A local broker who handles paperwork at a foreign government office on your behalf. |
| **Pass-Through Fee** | Money we collect from the customer solely to pay the government PTO or a local agent. This is **not** our profit. | A travel agent collecting airline ticket money separately from their own booking fee. |
| **Reconciliation** | Matching three things together to prove a payment succeeded: (1) what the customer approved, (2) what left our bank, and (3) the official receipt from the PTO. | Balancing your checkbook against your bank statement and store receipts. |
| **Outside Counsel** | An external law firm hired by a company to help write or defend patents. | Hiring an outside CPA instead of doing taxes in-house. |
| **LEDES** | A standard digital invoice format that law firms use to bill corporate legal departments. *(Phase 2 / Enterprise)* | A standardized receipt template so corporate accounting software can read legal bills automatically. |

---

# Part 2: Day-in-the-Life Walkthrough

To see how the whole system works, follow **Acme Robotics Inc.** through one complete cycle:

1. **Onboarding:** Acme’s Admin signs up on our platform, activates the **Standard Plan ($500/month)**, and receives their first monthly software invoice.
2. **Adding Assets & Grant PDFs:** Acme’s IP Manager adds two patents (one in the **United States**, one in **Europe**) and uploads the official **Patent Grant PDF** for each as proof of the grant date.
3. **Deadline Calculation:** Our software automatically calculates when the next renewal fees are due based on each patent’s grant date. The IP Manager double-checks the dates and clicks **Verify**.
4. **Pay / Don't Pay Decision:** Sixty days before the deadline, the software shows Acme an itemized estimate:
   - Official Government Fee: $2,000
   - Local Agent Fee: $0 (U.S.) or $150 (foreign agent)
   - Our Platform Service Fee: $150
   The IP Manager clicks **Pay** on both patents.
5. **Finance Approval:** Acme’s Finance Approver reviews the total cost and clicks **Approve**. *(No money moves until Finance approves.)*
6. **Paying the PTOs:** Behind the scenes, our platform pays each PTO using whatever method that government office requires (instant online payment, scheduled bulk file, or sending an instruction to a local agent).
7. **Confirmation, Receipt Storage & Invoicing:** Once we receive the official receipt from the PTO, we attach the **Receipt PDF** permanently to the patent record, mark the renewal as **Paid**, calculate the next deadline years in the future, and send Acme an itemized **Renewal Invoice**.

```mermaid
sequenceDiagram
    actor IP as IP Manager (Acme)
    actor FIN as Finance Approver (Acme)
    participant SYS as Our IP Platform
    participant PTO as Patent Office (Mock PTO)

    IP->>SYS: 1. Add Patent & Verify Calculated Deadline
    SYS-->>IP: 2. Show Upcoming Renewal + Itemized Quote
    IP->>SYS: 3. Click "PAY"
    SYS-->>FIN: 4. Request Budget Approval
    FIN->>SYS: 5. Click "APPROVE"
    SYS->>PTO: 6. Submit Payment (API / Bulk File / Local Agent)
    PTO-->>SYS: 7. Return Official Receipt
    SYS->>SYS: 8. Reconcile Receipt & Roll Over Next Deadline
    SYS-->>FIN: 9. Send Itemized Renewal Invoice + Receipt
```

---

# Part 3: Plain-English Business Requirements Document (BRD)

## 1. Business Goals & Revenue Model
The platform serves corporate legal teams and law firms as isolated customer accounts (each legal entity sees only its own data and bills). The platform generates two distinct billing streams:
- **Software Subscription Revenue:** A single **Standard Plan** ($500/month flat fee) billed automatically on signup and every month thereafter.
- **Renewal Service Revenue:** A transparent per-renewal **Platform Service Fee** billed whenever a customer uses us to pay a PTO. Government fees and local-agent fees are tracked separately as **pass-through costs**.

## 2. Who Uses the System (User Roles)
- **Company Admin:** Signs up the company, manages the monthly software subscription, adds users, and assigns roles.
- **IP Manager / Paralegal:** Enters patents and trademarks, verifies calculated deadlines, and makes **Pay** or **Let Lapse (Don't Pay)** decisions.
- **Finance Approver:** Reviews renewal cost estimates, approves spending before any money moves, and downloads invoices.
- **Platform Operations (Our Internal Team):** Handles exceptions—such as failed PTO payments, missing receipts, or local-agent fee discrepancies—before statutory deadlines expire.

## 3. Functional Requirements (MVP vs. Phase 2)

To keep the prototype focused, requirements are tagged as **MVP (Build Now)** or **Phase 2 (Enterprise Later)**.

| ID | Capability | Priority | Plain-English Requirement |
|---|---|---|---|
| **BR-01** | Software Subscription | **MVP** | A company can sign up, activate the single Standard Plan ($500/month), attach a mock payment method, and receive monthly software invoices. |
| **BR-02** | Asset & Deadline Tracking | **MVP** | Users can add patents and trademarks with jurisdiction, grant/registration dates, and an attached source document (such as a Patent Grant PDF). The system calculates renewal deadlines and requires human verification before they become active. |
| **BR-03** | Itemized Quotes & Decisions | **MVP** | For every verified deadline, the system shows a clear cost breakdown (Official PTO Fee + Agent Fee + Platform Service Fee) and lets the IP Manager choose **Pay** or **Let Lapse**. |
| **BR-04** | Finance Approval Gate | **MVP** | A "Pay" decision does nothing until a Finance Approver signs off. |
| **BR-05** | Multi-Channel PTO Payments | **MVP** | The system pays three different mocked PTOs behind the scenes so the customer has one simple experience: **(1) Instant Online PTO**, **(2) Bulk File PTO**, and **(3) Local Agent PTO**. |
| **BR-06** | Receipt Matching & Rollover | **MVP** | A payment is only marked **Paid** once an official receipt is matched to the order. Once confirmed, the system automatically schedules the next renewal window. |
| **BR-07** | Exception Queue | **MVP** | If a PTO times out, rejects a payment, or charges a different fee than expected, the item goes to our Platform Operations queue with an urgency alert based on how close the deadline is. |
| **BR-08** | Separated Client Invoicing | **MVP** | Software subscription invoices and renewal invoices are generated separately, with renewal invoices clearly separating pass-through PTO/agent fees from our service fee. |
| **BR-09** | Document Attachments | **MVP** | Users can upload, view, and download PDF attachments linked to an asset (grant certificates) or a payment (official PTO/agent receipts). Full enterprise DMS (versioning, OCR, templates) remains Phase 2. |
| **BR-10** | Ideation & Prior-Art | Phase 2 | Employees submit new invention ideas; review committees score them before deciding whether to file a patent. |
| **BR-11** | Outside Counsel & LEDES | Phase 2 | External law firms log in to upload legal filings and submit standardized LEDES legal bills. |
| **BR-12** | Analytics & Valuation | Phase 2 | Executive dashboards predicting patent strength, renewal ROI, and competitor filing trends. |

## 4. The Three Mocked Patent Offices (What We Are Simulating)
Real patent offices around the world do not all work the same way. Our MVP simulates three realistic payment methods:

1. **Instant Online PTO (API Mock):** We send the payment electronically and get an instant receipt back. *Failure to simulate:* The connection times out after we send the request, so we don't immediately know if the payment went through.
2. **Bulk File PTO (Batch Mock, like USPTO):** We bundle multiple approved payments into a single spreadsheet/file, submit it against a prefunded deposit account, and get a receipt file back later. *Failure to simulate:* Not enough money in the deposit account, or 1 out of 5 patents in the file is rejected.
3. **Local Agent PTO (Foreign Agent Mock):** We send a payment instruction to a foreign local agent, who pays the local government and uploads a receipt days later. *Failure to simulate:* The agent is slow to respond near the deadline, or the foreign exchange rate causes the final fee to differ from our estimate.

## 5. Golden Business Rules (Never Break These)
- **No silent payments:** Never send money to a PTO without both an IP Manager's "Pay" instruction and Finance approval.
- **"Sent" is not "Paid":** Never tell a customer a patent is renewed just because we sent the payment; wait for the verified receipt.
- **Never auto-retry a timeout:** If an online PTO times out, hold the payment and check its status first—never blindly send the money twice.
- **Unchangeable history:** Every deadline edit, approval, and payment status change must be permanently recorded with who did it, when, and why.
- **Honest accounting:** Never mix pass-through government/agent fees with our own software or service revenue.

## 6. How We Know the Prototype Works (Acceptance Checklist)
- [ ] **Happy Path:** Acme signs up, gets a $500 software invoice, adds a patent (with a Grant PDF) and a trademark, verifies deadlines, approves renewals across all 3 mocked PTOs, downloads the stored Receipt PDFs, sees the next deadlines roll over, and gets an itemized renewal invoice.
- [ ] **Timeout Safety:** When the Instant Online PTO times out, the system does **not** double-pay and routes the item to Platform Operations.
- [ ] **Partial Batch Failure:** When 1 item in a Bulk File PTO batch fails, the successful items are marked **Paid** while the failed item is flagged for Operations review.
