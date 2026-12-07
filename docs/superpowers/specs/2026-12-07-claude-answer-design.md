# Optional Claude answer

The default price query looks up the latest notice visible to the fixture caller and prints the stored amount, date and PDF page link. The explicit `--answer claude` flag asks for a one-sentence answer from that same evidence. The extracted fields are enough to answer the price question. Sending the PDF would support broader questions and would increase the payload and validation work.

Reuse the PostgreSQL library-grant query as the first step. The only evidence eligible for the Claude API is the original synthetic fixture, checked by its digest and expected facts. An empty result or an ineligible fixture makes zero model requests. The request contains the product code, currency, amount, date and a request-local reference. Caller identity and source links stay local.

The adapter uses the Claude Messages API with a JSON schema. The app checks the response against the evidence and renders the trusted PDF citation itself. An unavailable adapter or invalid answer falls back to the authorized offline answer. CI uses scripted transport responses. Live Claude and Microsoft 365 are deferred.
