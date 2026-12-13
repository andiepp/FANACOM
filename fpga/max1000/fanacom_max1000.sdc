create_clock -name CLK12M -period 83.333 [get_ports {CLK12M}]
derive_pll_clocks
derive_clock_uncertainty

# c0 (10 MHz) only clocks the ADC's hard block; its control core synchronises what it takes from it
set_clock_groups -asynchronous -group [get_clocks {*pll1|clk[0]}] -group [get_clocks {*pll1|clk[1]}] -group [get_clocks {CLK12M}]

# the button and the serial input are synchronised in the logic; the outputs drive LEDs, RC filters and
# the USB serial chip
set_false_path -from [get_ports {USER_BTN UART_RXD}]
set_false_path -to   [get_ports {LED[*] DAC[*] CMP[*] UART_TXD}]
