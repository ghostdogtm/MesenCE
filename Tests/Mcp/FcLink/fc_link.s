; FC-LINK v1 - link cable between two Famicom consoles (expansion port).
;
; Wiring: OUT1 -> partner /D1 (master: CLK, slave: ACK)
;         OUT2 -> partner /D2 (DATA)
;         /D3 tied to GND in the master's plug (role strap)
; The inputs of $4017 are inverted: a line driven high reads 0, an unconnected input reads 0.
;
; One byte, both directions at once, MSB first, 4 phases per bit:
;   1. master sets DATA, then (separate write) raises CLK
;   2. slave sees CLK=1, reads DATA, sets its DATA, then (separate write) raises ACK
;   3. master sees ACK=1, reads DATA, lowers CLK
;   4. slave sees CLK=0, lowers ACK; master waits for ACK=0
; A byte ends with every line low (idle).
;
; OUT0 (joypad strobe) shares $4016 with the cable: every write to $4016 must keep bits 1-2
; from fcl_out, e.g.  lda fcl_out / ora #1 / sta $4016 / and #$FE / sta $4016

FCL_OUT_PORT  = $4016
FCL_IN_PORT   = $4017

FCL_CLK       = $02        ; OUT1
FCL_DATA      = $04        ; OUT2
FCL_IN_CLK    = $02        ; $4017 bit 1
FCL_IN_DATA   = $04        ; $4017 bit 2
FCL_IN_MASTER = $08        ; $4017 bit 3
FCL_IN_LINES  = $06

FCL_TIMEOUT   = 9          ; outer loop count of every wait: about one NTSC frame

FCL_NOSTART   = 1          ; slave only: the master never started a byte
FCL_ABORTED   = 2          ; the partner stopped answering in the middle of a byte

.zeropage
fcl_out:  .res 1           ; shadow of the value written to $4016
fcl_tx:   .res 1
fcl_rx:   .res 1
fcl_bit:  .res 1

.code

; Releases the cable lines. Call once at startup.
fcl_init:
	lda #0
	sta fcl_out
	sta FCL_OUT_PORT
	rts

; A = FCL_IN_MASTER (Z clear) on the master console, 0 on the slave or without a cable.
fcl_detect:
	lda FCL_IN_PORT
	and #FCL_IN_MASTER
	rts

; Carry clear once the partner holds both lines low, carry set after about a frame.
; A console without a cable never sees this state. Clobbers A, X, Y.
fcl_wait_idle:
	ldy #FCL_TIMEOUT
	ldx #0
@poll:
	lda FCL_IN_PORT
	and #FCL_IN_LINES
	cmp #FCL_IN_LINES
	beq @idle
	dex
	bne @poll
	dey
	bne @poll
	sec
	rts
@idle:
	clc
	rts

; Raises or lowers DATA according to the carry (one write). A = new value of fcl_out.
fcl_put_data:
	lda fcl_out
	and #<~FCL_DATA
	bcc @write
	ora #FCL_DATA
@write:
	sta fcl_out
	sta FCL_OUT_PORT
	rts

fcl_clk_high:
	lda fcl_out
	ora #FCL_CLK
	sta fcl_out
	sta FCL_OUT_PORT
	rts

fcl_clk_low:
	lda fcl_out
	and #<~FCL_CLK
	sta fcl_out
	sta FCL_OUT_PORT
	rts

; Lowers CLK/ACK, then DATA. Keeps the carry.
fcl_release:
	jsr fcl_clk_low
	and #<~FCL_DATA
	sta fcl_out
	sta FCL_OUT_PORT
	rts

fcl_abort:
	jsr fcl_release
	lda #FCL_ABORTED
	sec
	rts

; Waits until the partner's CLK/ACK line is high. Carry set on timeout.
fcl_wait_clk_high:
	ldy #FCL_TIMEOUT
	ldx #0
@poll:
	lda FCL_IN_PORT
	and #FCL_IN_CLK
	beq @done              ; inverted input
	dex
	bne @poll
	dey
	bne @poll
	sec
	rts
@done:
	clc
	rts

; Waits until the partner's CLK/ACK line is low. Carry set on timeout.
fcl_wait_clk_low:
	ldy #FCL_TIMEOUT
	ldx #0
@poll:
	lda FCL_IN_PORT
	and #FCL_IN_CLK
	bne @done
	dex
	bne @poll
	dey
	bne @poll
	sec
	rts
@done:
	clc
	rts

; Shifts the partner's DATA bit into fcl_rx.
fcl_get_data:
	lda FCL_IN_PORT
	and #FCL_IN_DATA
	eor #FCL_IN_DATA       ; inverted input
	cmp #1                 ; carry = data bit
	rol fcl_rx
	rts

; Master side. A = byte to send. Returns A = byte received, carry clear;
; or carry set and A = FCL_ABORTED. Clobbers X, Y.
fcl_master_exchange:
	sta fcl_tx
	lda #8
	sta fcl_bit
@bit:
	asl fcl_tx
	jsr fcl_put_data
	jsr fcl_clk_high
	jsr fcl_wait_clk_high
	bcs fcl_abort
	jsr fcl_get_data
	jsr fcl_clk_low
	jsr fcl_wait_clk_low
	bcs fcl_abort
	dec fcl_bit
	bne @bit
	clc
	jsr fcl_put_data       ; DATA low: idle
	lda fcl_rx
	clc
	rts

; Slave side. Same result as fcl_master_exchange, plus A = FCL_NOSTART (carry set)
; when the master did not start a byte within about a frame.
fcl_slave_exchange:
	sta fcl_tx
	lda #8
	sta fcl_bit
@bit:
	jsr fcl_wait_clk_high
	bcc @clocked
	lda fcl_bit
	cmp #8
	bne fcl_abort
	lda #FCL_NOSTART
	sec
	rts
@clocked:
	jsr fcl_get_data
	asl fcl_tx
	jsr fcl_put_data
	jsr fcl_clk_high       ; ACK
	jsr fcl_wait_clk_low
	bcc @released
	jmp fcl_abort
@released:
	jsr fcl_clk_low
	dec fcl_bit
	bne @bit
	clc
	jsr fcl_put_data
	lda fcl_rx
	clc
	rts
